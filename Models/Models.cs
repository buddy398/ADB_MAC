using AdbDeck.Infrastructure;

namespace AdbDeck.Models;

public enum DeviceState { Disconnected, Connecting, Online, Offline, Unauthorized, Other }

public enum DeviceKind { Usb, Network, Emulator }

public enum AppPage { Devices, Scan, Install, Commands, Settings }

public enum ToastKind { Info, Success, Warning, Error }

/// <summary>목록에 저장되는 장비. 네트워크 장비는 연결이 끊겨도 목록에 남는다.</summary>
public sealed class SavedDevice
{
    public string Serial { get; set; } = "";
    public string? Alias { get; set; }
    public string? Model { get; set; }
}

/// <summary>
/// 테스트 대상 프로젝트. 선택한 프로젝트의 패키지명이 명령의 {pkg} 자리에 들어가고,
/// 프로젝트마다 전용 테스트 명령을 따로 둘 수 있다.
/// </summary>
public sealed class ProjectInfo : ObservableObject
{
    private string _name = "";
    private string _packageName = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public string PackageName { get => _packageName; set => Set(ref _packageName, value ?? ""); }
}

public sealed class SavedCommand
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>비어 있지 않으면 그 프로젝트 전용 테스트 명령이고, 그 프로젝트를 선택했을 때만 보인다.</summary>
    public string ProjectId { get; set; } = "";

    /// <summary>
    /// 분류보다 한 단계 위의 묶음: "일반", "패키지", "내 PC". 비어 있으면 명령 내용으로 정한다
    /// (PC 명령 → 내 PC, 패키지명이 들어 있으면 → 패키지, 그 밖은 → 일반).
    /// </summary>
    public string Section { get; set; } = "";

    /// <summary>명령어 화면에서 묶어 보여 줄 분류. 비어 있으면 "기타".</summary>
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>
    /// adb 뒤에 올 내용. 여러 줄이면 장비마다 위에서부터 차례로 실행한다.
    /// "@wait 초" 는 대기, "@try 명령" 은 실패해도 다음 줄로 넘어간다.
    /// </summary>
    public string Command { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>true 면 장비 지정(-s) 없이 한 번만 실행한다.</summary>
    public bool IsGlobal { get; set; }

    /// <summary>true 면 실행 전에 대상 장비를 보여 주고 확인을 받는다.</summary>
    public bool Confirm { get; set; }

    /// <summary>true 면 adb 가 아니라 이 PC 에서 PowerShell 스크립트로 실행한다 (Command 전체가 스크립트).</summary>
    public bool IsPc { get; set; }

    /// <summary>PC 명령을 관리자 권한 PowerShell 창에서 실행한다 (네트워크 설정 변경 등).</summary>
    public bool Elevated { get; set; }

    /// <summary>내장 명령이 처음 들어간 목록 버전. 저장하지 않으며 병합할 때만 쓴다.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int BuiltinSince { get; set; }

    /// <summary>목록에 보여 줄 한 줄 요약.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary
    {
        get
        {
            var lines = Command.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length <= 1 ? Command.Trim() : $"{lines[0]}   (+{lines.Length - 1}줄)";
        }
    }
}

public sealed class AppData
{
    public AppSettings Settings { get; set; } = new();
    public List<SavedDevice> Devices { get; set; } = new();
    public List<SavedCommand> Commands { get; set; } = new();
    public bool CommandsSeeded { get; set; }

    /// <summary>내장 명령어 목록을 어디까지 합쳤는지. 올라가면 새 명령만 추가한다.</summary>
    public int CommandSetVersion { get; set; }

    /// <summary>명령어 화면에서 펼쳐 둔 분류.</summary>
    public List<string> ExpandedCategories { get; set; } = new();

    /// <summary>프로젝트 목록 (프로젝트명 + 패키지명).</summary>
    public List<ProjectInfo> Projects { get; set; } = new();

    /// <summary>명령어 화면에서 접어 둔 섹션 (기본은 모두 펼침).</summary>
    public List<string> CollapsedSections { get; set; } = new();
}

public sealed record AdbDeviceInfo(string Serial, string RawState, string? Model);

public sealed record DeviceDetails(string Manufacturer, string Model, string AndroidVersion, string Sdk, int? Battery, string? IpAddress);

public sealed record Option(int Value, string Label);

public sealed class AppSettings : ObservableObject
{
    private string _adbPath = "";
    private string _scrcpyPath = "";
    private bool _autoRefresh = true;
    private int _refreshSeconds = 3;
    private bool _autoConnectOnStart;
    private int _scrcpyMaxSize;
    private int _scrcpyBitRate = 8;
    private int _scrcpyMaxFps;
    private bool _scrcpyStayAwake;
    private bool _scrcpyTurnScreenOff;
    private bool _scrcpyAlwaysOnTop;
    private bool _scrcpyNoAudio;
    private bool _scrcpyShowTouches;
    private string _scrcpyExtraArgs = "";
    private string _scanRange = "";
    private string _scanPorts = "5555";
    private int _scanTimeoutMs = 400;
    private bool _scanExamplesExpanded;
#if DISTRIBUTION
    private string _packageName = "";
#else
    private string _packageName = "com.bitkit.agent";
#endif
    private string _selectedProjectId = "";
    private string _apkFolder = "";
    private bool _installLaunchAfter = true;

    /// <summary>비어 있으면 자동 감지.</summary>
    public string AdbPath { get => _adbPath; set => Set(ref _adbPath, value ?? ""); }
    public string ScrcpyPath { get => _scrcpyPath; set => Set(ref _scrcpyPath, value ?? ""); }

    public bool AutoRefresh { get => _autoRefresh; set => Set(ref _autoRefresh, value); }
    public int RefreshSeconds { get => _refreshSeconds; set => Set(ref _refreshSeconds, Math.Clamp(value, 1, 120)); }
    public bool AutoConnectOnStart { get => _autoConnectOnStart; set => Set(ref _autoConnectOnStart, value); }

    /// <summary>0 이면 원본 해상도.</summary>
    public int ScrcpyMaxSize { get => _scrcpyMaxSize; set => Set(ref _scrcpyMaxSize, Math.Max(0, value)); }
    public int ScrcpyBitRate { get => _scrcpyBitRate; set => Set(ref _scrcpyBitRate, Math.Clamp(value, 1, 200)); }
    /// <summary>0 이면 제한 없음.</summary>
    public int ScrcpyMaxFps { get => _scrcpyMaxFps; set => Set(ref _scrcpyMaxFps, Math.Clamp(value, 0, 240)); }
    public bool ScrcpyStayAwake { get => _scrcpyStayAwake; set => Set(ref _scrcpyStayAwake, value); }
    public bool ScrcpyTurnScreenOff { get => _scrcpyTurnScreenOff; set => Set(ref _scrcpyTurnScreenOff, value); }
    public bool ScrcpyAlwaysOnTop { get => _scrcpyAlwaysOnTop; set => Set(ref _scrcpyAlwaysOnTop, value); }
    public bool ScrcpyNoAudio { get => _scrcpyNoAudio; set => Set(ref _scrcpyNoAudio, value); }
    public bool ScrcpyShowTouches { get => _scrcpyShowTouches; set => Set(ref _scrcpyShowTouches, value); }
    public string ScrcpyExtraArgs { get => _scrcpyExtraArgs; set => Set(ref _scrcpyExtraArgs, value ?? ""); }

    public string ScanRange { get => _scanRange; set => Set(ref _scanRange, value ?? ""); }
    public string ScanPorts { get => _scanPorts; set => Set(ref _scanPorts, value ?? ""); }
    public int ScanTimeoutMs { get => _scanTimeoutMs; set => Set(ref _scanTimeoutMs, Math.Clamp(value, 50, 10000)); }

    /// <summary>
    /// 프로젝트 기능이 생기기 전에 쓰던 단일 패키지명. 이제는 처음 한 번 프로젝트로 옮길 때만 읽는다.
    /// </summary>
    public string PackageName { get => _packageName; set => Set(ref _packageName, value ?? ""); }

    /// <summary>명령어 화면에서 선택한 프로젝트.</summary>
    public string SelectedProjectId { get => _selectedProjectId; set => Set(ref _selectedProjectId, value ?? ""); }

    /// <summary>APK 설치 화면에서 고른 폴더. 이 폴더의 *.apk 를 목록으로 보여 준다.</summary>
    public string ApkFolder { get => _apkFolder; set => Set(ref _apkFolder, value ?? ""); }

    /// <summary>설치가 끝나면 앱을 실행할지.</summary>
    public bool InstallLaunchAfter { get => _installLaunchAfter; set => Set(ref _installLaunchAfter, value); }

    /// <summary>스캔 화면의 입력 예시를 펼쳐 둘지.</summary>
    public bool ScanExamplesExpanded { get => _scanExamplesExpanded; set => Set(ref _scanExamplesExpanded, value); }
}
