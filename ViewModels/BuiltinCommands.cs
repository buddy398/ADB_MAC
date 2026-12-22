using AdbDeck.Models;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

/// <summary>
/// 처음 실행할 때(또는 목록 버전이 올라갔을 때) 명령어 목록에 합쳐 넣는 내장 명령어.
/// ADB_명령어_모음.md 를 앱에서 바로 실행되도록 옮긴 것이다:
///   · 앞의 "adb -s IP:포트" 는 뺀다 (선택한 장비마다 앱이 붙인다)
///   · PC 쪽 파이프 "| findstr" 는 장비에서 도는 "| grep" 으로 바꾼다
///   · PC 의 파일은 {file} 로 두어 실행할 때 고르게 한다
///   · 여러 줄 블록은 한 명령으로 묶는다 (@wait, @try 사용)
/// </summary>
internal static class BuiltinCommands
{
    /// <summary>목록을 바꾸면 올린다. 저장된 값보다 크면 새 명령만 추가된다.</summary>
    public const int Version = 4;

#if !DISTRIBUTION   // 사내 프로젝트·패키지명은 배포판에 넣지 않는다.
    // 처음 실행할 때 만들어 두는 프로젝트. Id 는 내장 테스트 명령이 가리키는 고정 값이다.
    public const string ProjectBitkit = "bitkit-agent";
    public const string ProjectDoohAgent = "dooh2-agent";
    public const string ProjectDoohPlayer = "dooh2-player";

    public static readonly (string Id, string Name, string Package)[] DefaultProjects =
    {
        (ProjectBitkit, "BitKit Agent", "com.bitkit.agent"),
        (ProjectDoohAgent, "DOOH 2.0 Agent", "com.dooh2.agent"),
        (ProjectDoohPlayer, "DOOH 2.0 Player", "com.dooh2.player"),
    };
#endif

    /// <summary>명령에서 패키지명이 들어갈 자리. 실행할 때 설정한 패키지명으로 바뀐다.</summary>
    public const string PackageToken = "{pkg}";

#if !DISTRIBUTION
    /// <summary>{pkg} 가 생기기 전(목록 버전 1~2)에 명령마다 직접 적혀 있던 패키지명.</summary>
    public const string LegacyPackage = "com.bitkit.agent";
#endif


    public const string Uncategorized = "기타";

    // 섹션: 분류보다 한 단계 위의 묶음.
    public const string SectionGeneral = "일반";
    public const string SectionPackage = "패키지";
    public const string SectionProject = "프로젝트 테스트";
    public const string SectionPc = "내 PC";

    /// <summary>화면에 나오는 순서. 프로젝트 테스트는 맨 아래에 둔다.</summary>
    public static readonly string[] SectionOrder = { SectionGeneral, SectionPackage, SectionPc, SectionProject };

    // 내장 명령은 패키지명을 직접 적지 않고 {pkg} 로 둔다.
    private const string Pkg = PackageToken;

    private const string Connect = "기기 접속";
    private const string Info = "기기 정보 확인";
    private const string Install = "앱 설치 / 삭제";
    private const string AppRun = "앱 실행 / 종료 / 서비스";
    private const string Package = "앱 패키지 / 버전 / 상태";
    private const string Capture = "화면 캡쳐";
    private const string Transfer = "파일 전송";
    private const string CaptureDebug = "캡쳐 디버그 폴더";
    private const string Files = "파일 / 폴더 관리";
    private const string Log = "로그 확인";
    private const string Display = "해상도 / DPI / 회전";
    private const string Misc = "볼륨 / 설정 / 브라우저";
    private const string Activity = "현재 Activity";
    private const string Broadcast = "Broadcast 테스트";
#if !DISTRIBUTION
    private const string Agent = "BitKit Agent 디버그";
    private const string Dooh = "DOOH 2.0 디버그";
#endif
    private const string Control = "단말 제어";
    private const string PcNetwork = "네트워크 설정";
    private static readonly string PcMisc = Platform.IsMac ? "Mac 기타" : "PC 기타";

#if DISTRIBUTION
    /// <summary>분류 표시 순서. 배포판에는 사내 프로젝트 분류가 없다.</summary>
    public static readonly string[] CategoryOrder =
    {
        Connect, Info, Install, AppRun, Package, Capture, Transfer, CaptureDebug, Files,
        Log, Display, Misc, Activity, Broadcast, Control, PcNetwork, PcMisc,
    };
#else
    /// <summary>분류 표시 순서. 여기에 없는 분류는 그 뒤에 처음 나온 순서대로 온다.</summary>
    public static readonly string[] CategoryOrder =
    {
        Connect, Info, Install, AppRun, Package, Capture, Transfer, CaptureDebug, Files,
        Log, Display, Misc, Activity, Broadcast, Agent, Dooh, Control, PcNetwork, PcMisc,
    };
#endif

#if !DISTRIBUTION
    /// <summary>예전 기본 명령 중 문서의 명령으로 대체된 것 (이름, 명령). 손대지 않았으면 지운다.</summary>
    public static readonly (string Name, string Command)[] Replaced =
    {
        ("IP 주소", "shell ip -f inet addr show"),
    };

    /// <summary>예전 기본 명령 중 내용이 바뀐 것 (이전 명령 → 새 명령).</summary>
    public static readonly (string Old, string New)[] Updated =
    {
        ("shell dumpsys activity activities | grep -E 'mResumedActivity|topResumedActivity'",
         "shell dumpsys activity activities | grep ResumedActivity"),
        // 안전 설치의 확인 단계는 "grep bitkit.agent" 로 적혀 있어서 단순 치환으로는 옮겨지지 않는다.
        (SafeInstall(LegacyPackage, "bitkit.agent"), SafeInstall(PackageToken, PackageToken)),
    };

    /// <summary>agent 안전 설치: 서비스 정상 종료 → 대기 → 복사·설치·동기화 → 확인.</summary>
    private static string SafeInstall(string package, string grepFor) =>
        $"shell am stopservice {package}/.service.AgentService\n" +
        "@wait 5\n" +
        "push \"{file}\" /data/local/tmp/agent.apk\n" +
        "shell \"pm install -r -d /data/local/tmp/agent.apk; sync; rm /data/local/tmp/agent.apk\"\n" +
        $"shell \"pm list packages | grep {grepFor}; dumpsys role | grep -A1 android.app.role.HOME; ls -ld /data/user/0/{package}\"";

    public static List<SavedCommand> Create() => DeviceCommands().Concat(ComputerCommands()).ToList();

    /// <summary>장비로 보내는 adb 명령. 운영체제와 상관없이 같다.</summary>
    private static List<SavedCommand> DeviceCommands() => new()
    {
        // ── 기기 접속 ──
        C(Connect, "기기 목록 확인", "devices", global: true),
        C(Connect, "기기 상세 목록", "devices -l", "모델·transport 포함", global: true),
        C(Connect, "무선 디버깅 IP·포트 조회 (mDNS)", "mdns services", "재부팅마다 바뀌는 포트 확인", global: true),
        C(Connect, "기기 연결", "connect {serial}", "선택한 장비의 IP:포트로 연결"),
        C(Connect, "기기 연결 해제", "disconnect {serial}"),
        C(Connect, "USB → TCP/IP 모드 전환", "tcpip 5555", "무선 연결 대기 포트 열기"),
        C(Connect, "ADB 서버 재시작", "kill-server\nstart-server", "무선 연결이 모두 끊어집니다", global: true, confirm: true),

        // ── 기기 정보 확인 ──
        C(Info, "모델명", "shell getprop ro.product.model"),
        C(Info, "Android 버전", "shell getprop ro.build.version.release"),
        C(Info, "Android SDK 버전", "shell getprop ro.build.version.sdk"),
        C(Info, "화면 해상도", "shell wm size"),
        C(Info, "화면 DPI", "shell wm density"),
        C(Info, "배터리 상태", "shell dumpsys battery"),
        C(Info, "네트워크 상태", "shell dumpsys connectivity"),
        C(Info, "Wi-Fi 상태", "shell dumpsys wifi"),
        C(Info, "IP 주소", "shell ip addr"),

        // ── 앱 설치 / 삭제 ──
        C(Install, "APK 설치", "install \"{file}\"", "PC 의 APK 파일을 골라 설치"),
        C(Install, "APK 업데이트 설치", "install -r \"{file}\""),
        C(Install, "APK 다운그레이드 허용(강제) 설치", "install -r -d \"{file}\""),
        C(Install, "기기로 APK 복사", "push \"{file}\" /sdcard/Download/app-debug.apk"),
        C(Install, "기기 안 APK 설치", "shell pm install -r /sdcard/Download/app-debug.apk"),
        C(Install, "설치 직후 기본 홈 지정", $"shell cmd role add-role-holder --user 0 android.app.role.HOME {Pkg}"),
        C(Install, "기본 홈 지정 확인", "shell \"dumpsys role | grep -A1 android.app.role.HOME\""),
        C(Install, "agent 안전 설치 (권장)", SafeInstall(Pkg, Pkg),
            "서비스 정상 종료 → 5초 대기 → 복사·설치·동기화 → 확인", confirm: true),
        C(Install, "앱 삭제", $"uninstall {Pkg}", confirm: true),
        C(Install, "앱 데이터 삭제", $"shell pm clear {Pkg}", confirm: true),

        // ── 앱 실행 / 종료 / 서비스 ──
        C(AppRun, "앱 실행 (런처 인텐트)", $"shell monkey -p {Pkg} 1"),
        C(AppRun, "Activity 직접 실행", $"shell am start -n {Pkg}/.MainActivity"),
        C(AppRun, "앱 강제 종료", $"shell am force-stop {Pkg}"),
        C(AppRun, "앱 서비스 시작", $"shell am startservice -n {Pkg}/.AgentService"),
        C(AppRun, "Foreground Service 시작", $"shell am start-foreground-service -n {Pkg}/.AgentService"),
        C(AppRun, "앱 서비스 중지", $"shell am stopservice -n {Pkg}/.AgentService"),

        // ── 앱 패키지 / 버전 / 상태 ──
        C(Package, "앱 버전 확인", $"shell dumpsys package {Pkg} | grep version"),
        C(Package, "패키지 검색", "shell pm list packages | grep bitkit", section: SectionPackage),
        C(Package, "앱 설치 여부 확인", $"shell pm list packages | grep {Pkg}"),
        C(Package, "APK 설치 경로 확인", $"shell pm path {Pkg}"),
        C(Package, "앱 권한 확인", $"shell dumpsys package {Pkg} | grep permission"),
        C(Package, "앱 프로세스 확인", $"shell ps -A | grep {Pkg}"),
        C(Package, "설치된 앱 (사용자)", "shell pm list packages -3", "사용자가 설치한 패키지 목록"),

        // ── 화면 캡쳐 ──
        C(Capture, "화면 캡쳐 (기기에 저장)", "shell screencap -p /sdcard/Download/screen.png"),
        C(Capture, "캡쳐 파일 PC로 가져오기", "pull /sdcard/Download/screen.png \"{home}/Downloads/screen.png\""),
        C(Capture, "캡쳐 후 바로 가져오기",
            "shell screencap -p /sdcard/Download/screen.png\n" +
            "pull /sdcard/Download/screen.png \"{home}/Downloads/screen.png\"",
            "PC 의 다운로드 폴더에 screen.png 로 저장"),

        // ── 파일 전송 ──
        C(Transfer, "PC 파일 → 기기", "push \"{file}\" /sdcard/Download/", "PC 의 파일을 골라 Download 폴더로"),
        C(Transfer, "기기 파일 → PC", "pull /sdcard/Download/file.png \"{home}/Downloads\""),
        C(Transfer, "기기 폴더 → PC", "pull /sdcard/EPC1330C \"{home}/Downloads/EPC1330C\""),
        C(Transfer, "기기 Download 폴더 전체 → PC", "pull /sdcard/Download \"{home}/Downloads/device_download\""),

        // ── 캡쳐 디버그 폴더 ──
        C(CaptureDebug, "캡쳐 디버그 폴더 모아서 가져오기",
            "@try pull /sdcard/EPC1330C/ \"{home}/Desktop/capture_debug/EPC1330C\"\n" +
            "@try pull /sdcard/Download/rotateCapture/ \"{home}/Desktop/capture_debug/rotateCapture\"\n" +
            "@try pull /sdcard/Download/partialRefresh/ \"{home}/Desktop/capture_debug/partialRefresh\"",
            "바탕화면 capture_debug 폴더로"),
        C(CaptureDebug, "222 테스트 폴더 가져오기", "pull /sdcard/222/ \"{home}/Desktop/capture_debug/222\""),
        C(CaptureDebug, "가져온 뒤 단말 정리",
            "@try shell rm /sdcard/Download/rotateCapture/*\n" +
            "@try shell rm /sdcard/Download/partialRefresh/*",
            "rotateCapture · partialRefresh 안의 파일 삭제", confirm: true),

        // ── 파일 / 폴더 관리 ──
        C(Files, "Download 폴더 목록", "shell ls /sdcard/Download"),
        C(Files, "Download 폴더 상세 목록", "shell ls -al /sdcard/Download"),
        C(Files, "특정 폴더 목록", "shell ls /sdcard/Download/rotateCapture"),
        C(Files, "특정 폴더 상세 목록", "shell ls -al /sdcard/Download/rotateCapture"),
        C(Files, "특정 파일 삭제", "shell rm /sdcard/Download/screen.png", confirm: true),
        C(Files, "Download 폴더 파일 전체 삭제", "shell rm /sdcard/Download/*", confirm: true),
        C(Files, "특정 확장자 파일 삭제", "shell rm /sdcard/Download/*.png", confirm: true),
        C(Files, "폴더 안 파일 전체 삭제", "shell rm /sdcard/Download/rotateCapture/*", confirm: true),
        C(Files, "폴더 안 이미지 전체 삭제", "shell rm /sdcard/Download/rotateCapture/*.png", confirm: true),
        C(Files, "폴더 전체 삭제", "shell rm -rf /sdcard/Download/rotateCapture", confirm: true),
        C(Files, "폴더 생성", "shell mkdir /sdcard/Download/rotateCapture"),
        C(Files, "폴더 강제 생성 (상위 포함)", "shell mkdir -p /sdcard/Download/rotateCapture"),

        // ── 로그 확인 ──
        C(Log, "전체 로그 (실시간)", "logcat", "출력 창의 중지 버튼으로 멈춥니다"),
        C(Log, "로그 초기화", "logcat -c"),
        // 앱 전용 로그 태그라서 패키지명은 없지만 패키지 섹션에 둔다.
        C(Log, "Agent 로그", "logcat -s AgentDebug", section: SectionPackage),
        C(Log, "로그 전송 관련 로그", "logcat -s LogSendDebug", section: SectionPackage),
        C(Log, "Event API 로그", "logcat -s EventLogsApi", section: SectionPackage),
        C(Log, "여러 태그 동시", "logcat -s AgentDebug LogSendDebug EventLogsApi", section: SectionPackage),
        C(Log, "로그 덤프 (파일 저장용)", "logcat -d", "실행 후 출력 창의 저장 버튼으로 파일에 저장"),
        C(Log, "Logcat 최근 200줄", "logcat -d -t 200"),

        // ── 해상도 / DPI / 회전 ──
        C(Display, "해상도 변경", "shell wm size 1600x1200"),
        C(Display, "DPI 변경", "shell wm density 240"),
        C(Display, "해상도 원복", "shell wm size reset"),
        C(Display, "DPI 원복", "shell wm density reset"),
        C(Display, "자동 회전 끄기", "shell settings put system accelerometer_rotation 0"),
        C(Display, "자동 회전 켜기", "shell settings put system accelerometer_rotation 1"),
        C(Display, "화면 회전 0도", "shell settings put system user_rotation 0", "자동 회전이 꺼져 있어야 적용"),
        C(Display, "화면 회전 90도", "shell settings put system user_rotation 1"),
        C(Display, "화면 회전 180도", "shell settings put system user_rotation 2"),
        C(Display, "화면 회전 270도", "shell settings put system user_rotation 3"),

        // ── 볼륨 / 설정 / 브라우저 ──
        C(Misc, "미디어 볼륨 0 (음소거)", "shell cmd media_session volume --stream 3 --set 0"),
        C(Misc, "미디어 볼륨 최대 (15)", "shell cmd media_session volume --stream 3 --set 15"),
        C(Misc, "설정 화면 띄우기", "shell am start -a android.settings.SETTINGS"),
        C(Misc, "Chrome 으로 URL 열기",
            "shell am start -W -a android.intent.action.VIEW -d \"https://hyumc.livebus.ai/dash/dash?station_id=990000001\" -p com.android.chrome",
            "station_id 는 장비에 맞게 바꿉니다"),

        // ── 현재 Activity ──
        // Android 11 은 "mResumedActivity:", 12 는 "ResumedActivity:" 로 출력하므로 공통 부분으로 찾는다.
        C(Activity, "현재 실행 중인 Activity", "shell dumpsys activity activities | grep ResumedActivity"),
        C(Activity, "현재 포커스 윈도우", "shell dumpsys window | grep mCurrentFocus"),

        // ── Broadcast 테스트 ──
        C(Broadcast, "액션만 전송", $"shell am broadcast -a {Pkg}.ACTION_TEST"),
        C(Broadcast, "문자열 extra 포함", $"shell am broadcast -a {Pkg}.ACTION_TEXT_RECEIVED --es text 'test message'"),
        C(Broadcast, "정수 extra 포함", $"shell am broadcast -a {Pkg}.ACTION_SCREEN_BRIGHTNESS --ei value 80"),

        // ── 프로젝트 테스트: BitKit Agent ──
        // 프로젝트 전용 명령은 그 프로젝트를 선택했을 때만 보이고, {pkg} 에 그 프로젝트의 패키지명이 들어간다.
        P(ProjectBitkit, Agent, "갱신 멈추기", $"shell am broadcast -a {Pkg}.DEBUG_REFRESH --es mode pause"),
        P(ProjectBitkit, Agent, "갱신 재개", $"shell am broadcast -a {Pkg}.DEBUG_REFRESH --es mode resume"),
        P(ProjectBitkit, Agent, "갱신 토글", $"shell am broadcast -a {Pkg}.DEBUG_REFRESH --es mode toggle", "현재 상태 반대로"),

        // ── 프로젝트 테스트: DOOH 2.0 Agent ──
        P(ProjectDoohAgent, Dooh, "콘텐츠·스케줄 초기화",
            $"shell am broadcast -n {Pkg}/.receiver.ContentResetReceiver -a {Pkg}.ACTION_CONTENT_RESET", confirm: true),
        P(ProjectDoohAgent, Dooh, "PlayList 오버라이드 (playYn=Y)",
            $"shell am broadcast -n {Pkg}/.receiver.PlaylistOverrideReceiver -a {Pkg}.ACTION_PLAYLIST_OVERRIDE --es playYn Y"),
        P(ProjectDoohAgent, Dooh, "UART 보율 자동 스캔",
            $"shell am broadcast -n {Pkg}/.receiver.UartTestReceiver -a {Pkg}.ACTION_UART_TEST --es scan baud"),
        P(ProjectDoohAgent, Dooh, "UART 단일 명령 전송 (DID_MNT_SFV)",
            $"shell am broadcast -n {Pkg}/.receiver.UartTestReceiver -a {Pkg}.ACTION_UART_TEST --es cmd DID_MNT_SFV"),

        // ── 프로젝트 테스트: DOOH 2.0 Player ──
        P(ProjectDoohPlayer, Dooh, "콘텐츠·스케줄 초기화",
            $"shell am broadcast -n {Pkg}/.debug.ContentResetReceiver -a {Pkg}.ACTION_CONTENT_RESET", confirm: true),
        P(ProjectDoohPlayer, Dooh, "디버그 오버레이 표시",
            $"shell am broadcast -n {Pkg}/.debug.DebugOverlayReceiver -a {Pkg}.ACTION_DEBUG_OVERLAY --ez show true"),
        P(ProjectDoohPlayer, Dooh, "디버그 오버레이 숨김",
            $"shell am broadcast -n {Pkg}/.debug.DebugOverlayReceiver -a {Pkg}.ACTION_DEBUG_OVERLAY --ez show false"),

        // ── 단말 제어 ──
        C(Control, "단말 재부팅", "reboot", confirm: true),
        C(Control, "홈 키 입력", "shell input keyevent KEYCODE_HOME"),
        C(Control, "뒤로 가기", "shell input keyevent KEYCODE_BACK"),
        C(Control, "전원 버튼", "shell input keyevent KEYCODE_POWER", "화면 켜기/끄기"),
        C(Control, "기본 런처(홈 앱) 설정",
            "shell cmd package set-home-activity --user 0 com.android.launcher3/.uioverrides.QuickstepLauncher\n" +
            "shell input keyevent KEYCODE_HOME",
            "홈 앱을 Android 기본 런처로 되돌리고 홈으로 이동"),
        C(Control, "현재 홈 앱 확인",
            "shell cmd package resolve-activity --brief -c android.intent.category.HOME -a android.intent.action.MAIN"),
    };

    /// <summary>
    /// 장비가 아니라 이 컴퓨터에서 실행하는 명령 (문서 19장). 운영체제마다 명령이 달라서
    /// Windows 는 PowerShell, macOS 는 zsh 용을 넣는다.
    /// </summary>
    private static List<SavedCommand> ComputerCommands() => Platform.IsWindows ? WindowsCommands() : MacCommands();

    private static List<SavedCommand> MacCommands() => new()
    {
        Pc(PcNetwork, "IP 설정 보기",
            "ifconfig | grep -E '^[a-z0-9]+:|inet '",
            "인터페이스별 IPv4 주소"),
        Pc(PcNetwork, "네트워크 포트 목록",
            "networksetup -listallhardwareports",
            "보조 IP 를 넣을 인터페이스 이름(en0 등) 확인"),
        Pc(PcNetwork, "보조 IP 추가 (192.168.0.250)",
            "ifconfig en0 alias 192.168.0.250 netmask 255.255.255.0",
            "192.168.0.x 라우터 장비 접근용. en0 은 Mac 에 맞게 바꿉니다. 재시동하면 사라집니다", elevated: true, confirm: true),
        Pc(PcNetwork, "보조 IP 제거 (192.168.0.250)",
            "ifconfig en0 -alias 192.168.0.250",
            "추가했던 보조 IP 를 뺍니다", elevated: true, confirm: true),
        Pc(PcMisc, "java 프로세스 전체 종료",
            "pkill java",
            "Gradle 데몬 등", confirm: true),
    };

    private static List<SavedCommand> WindowsCommands() => new()
    {
        Pc(PcNetwork, "IP 설정 보기",
            "Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' } | " +
            "Format-Table InterfaceAlias, IPAddress, PrefixLength, PrefixOrigin, SkipAsSource -AutoSize | Out-String -Width 200",
            "PC 의 IPv4 주소와 SkipAsSource 값"),
        Pc(PcNetwork, "네트워크 어댑터 목록",
            "Get-NetAdapter | Format-Table Name, Status, LinkSpeed, MacAddress -AutoSize | Out-String -Width 200",
            "보조 IP 를 넣을 인터페이스 이름 확인"),
        Pc(PcNetwork, "보조 IP 추가 (192.168.0.250)",
            "New-NetIPAddress -InterfaceAlias \"이더넷\" -IPAddress 192.168.0.250 -PrefixLength 24 -SkipAsSource $false",
            "192.168.0.x 라우터 장비 접근용. 인터페이스 이름은 PC 에 맞게 바꿉니다", elevated: true, confirm: true),
        Pc(PcNetwork, "보조 IP 의 SkipAsSource 끄기",
            "Set-NetIPAddress -IPAddress 192.168.0.250 -InterfaceAlias \"이더넷\" -SkipAsSource $false",
            "ping·포트는 되는데 adb 가 offline 으로 뜰 때", elevated: true, confirm: true),
        Pc(PcMisc, "java 프로세스 전체 종료",
            "taskkill /im java.exe /f",
            "Gradle 데몬 등", confirm: true),
    };
#endif

    private static SavedCommand C(string category, string name, string command, string description = "",
        bool global = false, bool confirm = false, string section = "") => new()
    {
        Section = section,
        Category = category,
        Name = name,
        Command = command,
        Description = description,
        IsGlobal = global,
        Confirm = confirm,
        BuiltinSince = 1,
    };

    /// <summary>특정 프로젝트 전용 테스트 명령.</summary>
    private static SavedCommand P(string projectId, string category, string name, string command, string description = "",
        bool confirm = false) => new()
    {
        ProjectId = projectId,
        Category = category,
        Name = name,
        Command = command,
        Description = description,
        Confirm = confirm,
        BuiltinSince = 1,
    };

    /// <summary>이 컴퓨터에서 셸(PowerShell / zsh)로 실행하는 명령. 목록 버전 2 에서 추가됐다.</summary>
    private static SavedCommand Pc(string category, string name, string script, string description = "",
        bool elevated = false, bool confirm = false) => new()
    {
        Section = SectionPc,
        Category = category,
        Name = name,
        Command = script,
        Description = description,
        IsPc = true,
        Elevated = elevated,
        Confirm = confirm,
        BuiltinSince = 2,
    };
}
