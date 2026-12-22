using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows.Input;
using Avalonia.Threading;
using AdbDeck.Dialogs;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

/// <summary>
/// APK 설치 화면: 고른 APK 파일(또는 고른 폴더 목록의 APK)을 연결된 장비(선택이 있으면 선택한 장비)에 설치한다.
/// 설치는 adb install 대신 장비로 복사한 뒤 pm install 로 한다 (큰 APK·느린 무선 연결에서 더 안정적).
/// </summary>
public sealed partial class MainViewModel
{
    private const string InstallTempPath = "/data/local/tmp/adbdeck_install.apk";
    private const int InstallTimeoutMs = 10 * 60 * 1000;

    private readonly ConcurrentQueue<string> _installLogQueue = new();
    private readonly DispatcherTimer _installLogTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _apkReloadTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private FileSystemWatcher? _apkWatcher;
    private int _apkListVersion;
    private bool _isInstalling;
    private string _apkListStatus = "";
    private string _installTitle = "";

    public ObservableCollection<ApkFileItem> ApkFiles { get; } = new();
    public ObservableCollection<InstallTargetItem> InstallTargets { get; } = new();

    public ICommand ChooseApkFileCommand { get; private set; } = null!;
    public ICommand ChooseApkFolderCommand { get; private set; } = null!;
    public ICommand OpenApkFolderCommand { get; private set; } = null!;
    public ICommand ReloadApkFilesCommand { get; private set; } = null!;
    public ICommand InstallApkCommand { get; private set; } = null!;
    public ICommand ClearInstallLogCommand { get; private set; } = null!;

    /// <summary>설치 기록에 덧붙일 텍스트. UI 스레드에서 발생한다.</summary>
    public event Action<string>? InstallLogAppended;
    public event Action? InstallLogCleared;

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (!Set(ref _isInstalling, value)) return;
            CommandRefresh.Invalidate();
        }
    }

    /// <summary>목록이 비었을 때의 안내. 비어 있으면 목록을 보여 준다.</summary>
    public string ApkListStatus { get => _apkListStatus; private set => Set(ref _apkListStatus, value); }

    public string ApkCountText => ApkFiles.Count == 0 ? "" : $"{ApkFiles.Count}개";

    /// <summary>진행 목록 위에 보여 줄 마지막 설치 (파일명).</summary>
    public string InstallTitle { get => _installTitle; private set => Set(ref _installTitle, value); }

    /// <summary>지금 [설치] 를 누르면 어느 장비에 들어가는지.</summary>
    public string InstallTargetText
    {
        get
        {
            int selected = Devices.Count(d => d.IsSelected);
            int online = InstallTargetDevices().Count;
            if (selected > 0)
                return online == selected
                    ? $"선택한 장비 {online}대에 설치합니다."
                    : $"선택한 장비 중 연결된 {online}대에 설치합니다. (연결 안 된 {selected - online}대 제외)";
            return online == 0
                ? "연결된 장비가 없습니다. [장비] 화면에서 먼저 연결하세요."
                : $"연결된 장비 {online}대 모두에 설치합니다. 일부만 설치하려면 [장비] 화면에서 선택하세요.";
        }
    }

    private void InitInstall()
    {
        ChooseApkFileCommand = new AsyncRelayCommand(_ => ChooseApkFileAsync(), _ => !IsInstalling, allowConcurrent: true);
        ChooseApkFolderCommand = new AsyncRelayCommand(ChooseApkFolderAsync);
        OpenApkFolderCommand = new RelayCommand(OpenApkFolder, () => Directory.Exists(Settings.ApkFolder));
        ReloadApkFilesCommand = new AsyncRelayCommand(ReloadApkFilesAsync, allowConcurrent: true);
        InstallApkCommand = new AsyncRelayCommand(p => InstallApkAsync((ApkFileItem)p!), _ => !IsInstalling, allowConcurrent: true);
        ClearInstallLogCommand = new RelayCommand(() =>
        {
            _installLogQueue.Clear();
            InstallLogCleared?.Invoke();
        });

        _installLogTimer.Tick += (_, _) => FlushInstallLog();
        _installLogTimer.Start();
        _apkReloadTimer.Tick += async (_, _) =>
        {
            _apkReloadTimer.Stop();
            await ReloadApkFilesAsync();
        };
        ApkFiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ApkCountText));

        WatchApkFolder();
        ApkListStatus = Settings.ApkFolder.Length == 0 ? "[APK 선택] 으로 파일을 고르거나, APK 가 있는 폴더를 선택하세요." : "";
    }

    private void ShutdownInstall()
    {
        _apkWatcher?.Dispose();
        _apkWatcher = null;
        _installLogTimer.Stop();
    }

    /// <summary>선택한 장비가 있으면 그중 연결된 것, 없으면 연결된 장비 전부.</summary>
    private List<DeviceItem> InstallTargetDevices()
    {
        var selected = Devices.Where(d => d.IsSelected).ToList();
        return (selected.Count > 0 ? selected : Devices.ToList()).Where(d => d.IsOnline).ToList();
    }

    // ───────────────────────── 파일 / 폴더 / 목록 ─────────────────────────

    /// <summary>APK 파일을 직접 골라 바로 설치한다. 목록은 그 파일이 있는 폴더로 바꾼다.</summary>
    private async Task ChooseApkFileAsync()
    {
        var start = Directory.Exists(Settings.ApkFolder) ? Settings.ApkFolder : Path.Combine(Platform.HomeFolder, "Downloads");
        var path = await Ui.PickFileAsync("설치할 APK 선택", start, ("APK 파일", "*.apk"));
        if (path == null) return;
        await InstallApkFileAsync(path);
    }

    private async Task InstallApkFileAsync(string path)
    {
        // 같은 폴더의 다른 APK 도 목록에서 바로 고를 수 있게 폴더를 맞춘다 (OnApkFolderChangedAsync 가 목록을 읽는다).
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Settings.ApkFolder = folder;

        var item = await Task.Run(() => new ApkFileItem(new FileInfo(path), ApkManifest.TryRead(path)));
        await InstallApkAsync(item);
    }

    private async Task ChooseApkFolderAsync()
    {
        var start = Directory.Exists(Settings.ApkFolder) ? Settings.ApkFolder : Path.Combine(Platform.HomeFolder, "Downloads");
        var folder = await Ui.PickFolderAsync("APK 폴더 선택", start);
        if (folder != null) Settings.ApkFolder = folder;   // OnApkFolderChangedAsync 가 이어서 목록을 읽는다.
    }

    private void OpenApkFolder()
    {
        try
        {
            Platform.OpenFolder(Settings.ApkFolder);
        }
        catch (Exception ex)
        {
            Toast("폴더를 열지 못했습니다\n" + ex.Message, ToastKind.Error);
        }
    }

    private async Task OnApkFolderChangedAsync()
    {
        WatchApkFolder();
        CommandRefresh.Invalidate();   // [폴더 열기] 활성 여부
        await ReloadApkFilesAsync();
    }

    private async Task ReloadApkFilesAsync()
    {
        var folder = Settings.ApkFolder;
        int version = ++_apkListVersion;
        if (folder.Length == 0)
        {
            ApkFiles.Clear();
            ApkListStatus = "[APK 선택] 으로 파일을 고르거나, APK 가 있는 폴더를 선택하세요.";
            return;
        }
        if (!Directory.Exists(folder))
        {
            ApkFiles.Clear();
            ApkListStatus = "폴더를 찾을 수 없습니다.\n" + folder;
            return;
        }

        List<ApkFileItem> items;
        try
        {
            // 패키지 정보는 APK 압축 안의 매니페스트만 읽으므로 빠르지만, 파일이 많을 수 있어 UI 밖에서 읽는다.
            items = await Task.Run(() => new DirectoryInfo(folder).EnumerateFiles("*.apk")
                .Where(f => f.Extension.Equals(".apk", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTime)
                .Select(f => new ApkFileItem(f, ApkManifest.TryRead(f.FullName)))
                .ToList());
        }
        catch (Exception ex)
        {
            if (version != _apkListVersion) return;
            ApkFiles.Clear();
            ApkListStatus = "폴더를 읽지 못했습니다.\n" + ex.Message;
            return;
        }
        if (version != _apkListVersion) return;

        ApkFiles.Clear();
        foreach (var item in items) ApkFiles.Add(item);
        ApkListStatus = items.Count == 0 ? "이 폴더에 APK 파일이 없습니다." : "";
    }

    /// <summary>폴더에 APK 가 새로 생기거나 바뀌면 (빌드 결과 복사 등) 목록을 다시 읽는다.</summary>
    private void WatchApkFolder()
    {
        _apkWatcher?.Dispose();
        _apkWatcher = null;
        var folder = Settings.ApkFolder;
        if (folder.Length == 0 || !Directory.Exists(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder, "*.apk")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            void Changed() => Dispatcher.UIThread.Post(() =>
            {
                _apkReloadTimer.Stop();
                _apkReloadTimer.Start();
            });
            watcher.Created += (_, _) => Changed();
            watcher.Changed += (_, _) => Changed();
            watcher.Deleted += (_, _) => Changed();
            watcher.Renamed += (_, _) => Changed();
            watcher.EnableRaisingEvents = true;
            _apkWatcher = watcher;
        }
        catch
        {
            // 감시를 못 해도 [새로고침] 으로 다시 읽을 수 있다.
        }
    }

    // ───────────────────────── 설치 ─────────────────────────

    private async Task InstallApkAsync(ApkFileItem apk)
    {
        if (!RequireAdb() || IsInstalling) return;
        if (!File.Exists(apk.FullPath))
        {
            Toast("파일이 없습니다. 목록을 다시 읽습니다.\n" + apk.FileName, ToastKind.Warning);
            await ReloadApkFilesAsync();
            return;
        }

        var devices = InstallTargetDevices();
        if (devices.Count == 0)
        {
            Toast("설치할 장비가 없습니다. 장비를 연결하세요. (선택한 장비가 있으면 그중 연결된 장비에만 설치합니다)", ToastKind.Warning);
            return;
        }

        var hooks = InstallHooks.For(apk.Package);
        var names = string.Join(", ", devices.Take(6).Select(d => d.DisplayName))
                    + (devices.Count > 6 ? $" 외 {devices.Count - 6}대" : "");
        var message = new StringBuilder()
            .AppendLine(apk.FileName)
            .AppendLine(apk.PackageText)
            .AppendLine()
            .Append($"대상 {devices.Count}대: {names}");
        if (hooks != null) message.AppendLine().AppendLine().Append(hooks.Summary);
        if (await FormDialog.ShowAsync("APK 설치", message.ToString(), Array.Empty<FormField>(), "설치") == null) return;

        IsInstalling = true;
        InstallTitle = apk.FileName;
        InstallTargets.Clear();
        var rows = devices.Select(d => new InstallTargetItem(d)).ToList();
        foreach (var row in rows) InstallTargets.Add(row);
        LogInstall($"\n── {DateTime.Now:HH:mm:ss}  {apk.FileName}  →  {rows.Count}대 ──");
        try
        {
            var results = await Task.WhenAll(rows.Select(row => InstallOnDeviceAsync(row, apk, hooks)));
            int ok = results.Count(r => r);
            int failed = results.Length - ok;
            LogInstall($"── 완료: 성공 {ok}대" + (failed > 0 ? $", 실패 {failed}대" : "") + " ──");
            Toast(failed == 0
                    ? $"설치 완료 · {apk.FileName} → {ok}대"
                    : $"설치 실패 {failed}대 · 성공 {ok}대\n오른쪽 설치 기록에서 원인을 확인하세요.",
                failed == 0 ? ToastKind.Success : ToastKind.Error);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    /// <summary>장비 한 대: (앞 단계) → 복사 → pm install → 동기화·임시 파일 삭제 → (뒤 단계 / 실행).</summary>
    private async Task<bool> InstallOnDeviceAsync(InstallTargetItem row, ApkFileItem apk, InstallHooks? hooks)
    {
        var tag = $"[{row.Name}]";
        try
        {
            if (hooks != null)
                foreach (var step in hooks.Before)
                    await RunInstallStepAsync(row, tag, step);

            row.Step("장비로 복사 중");
            var push = await InstallAdbAsync(row, tag, "push", apk.FullPath, InstallTempPath);
            if (!push.Ok)
            {
                row.Fail("복사 실패");
                return false;
            }

            row.Step("설치 중");
            var install = await InstallAdbAsync(row, tag, "shell", $"pm install -r -d {InstallTempPath}");
            bool installed = install.Text.Contains("Success", StringComparison.Ordinal);

            row.Step("정리 중");
            await InstallAdbAsync(row, tag, "shell", $"sync; rm -f {InstallTempPath}");
            if (!installed)
            {
                row.Fail("설치 실패 · " + FailureHint(install.Text));
                return false;
            }

            string done = "완료";
            if (hooks != null)
            {
                foreach (var step in hooks.After)
                {
                    if (step.IsLaunch && !Settings.InstallLaunchAfter) continue;
                    await RunInstallStepAsync(row, tag, step);
                }
            }
            else if (Settings.InstallLaunchAfter && apk.Package is { } package)
            {
                row.Step("앱 실행");
                // 런처 화면이 있는 앱만 실행된다 (서비스·홈 앱 등은 그대로 둔다).
                var launch = await InstallAdbAsync(row, tag, "shell", $"monkey -p {package} -c android.intent.category.LAUNCHER 1");
                if (!launch.Text.Contains("Events injected", StringComparison.Ordinal)) done = "완료 · 실행할 화면 없음";
            }

            row.Succeed(done);
            return true;
        }
        catch (Exception ex)
        {
            LogInstall($"{tag} 오류: {ex.Message}");
            row.Fail("오류 · " + ex.Message);
            return false;
        }
    }

    /// <summary>앞뒤 단계는 실패해도 멈추지 않는다 (기록만 남긴다).</summary>
    private async Task RunInstallStepAsync(InstallTargetItem row, string tag, InstallStep step)
    {
        row.Step(step.Label);
        if (step.WaitSeconds > 0)
        {
            LogInstall($"{tag} {step.WaitSeconds}초 대기");
            await Task.Delay(TimeSpan.FromSeconds(step.WaitSeconds));
        }
        if (step.Args != null)
            await InstallAdbAsync(row, tag, step.Args);
    }

    private async Task<ProcResult> InstallAdbAsync(InstallTargetItem row, string tag, params string[] args)
    {
        LogInstall($"{tag} adb -s {row.Serial} {string.Join(' ', args.Select(QuoteForLog))}");
        var result = await _adb.RunAsync(new[] { "-s", row.Serial }.Concat(args), InstallTimeoutMs);
        foreach (var line in result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            LogInstall($"{tag}   {line}");
        return result;
    }

    /// <summary>기록용 표시: 공백이 든 PC 경로만 따옴표로 감싼다.</summary>
    private static string QuoteForLog(string arg) => arg.Contains(' ') && Path.IsPathFullyQualified(arg) ? $"\"{arg}\"" : arg;

    /// <summary>pm install 의 실패 코드를 짧은 한국어 설명으로 바꾼다.</summary>
    private static string FailureHint(string output)
    {
        var m = System.Text.RegularExpressions.Regex.Match(output, @"(INSTALL_[A-Z_]+)");
        var code = m.Success ? m.Groups[1].Value : "";
        return code switch
        {
            "INSTALL_FAILED_UPDATE_INCOMPATIBLE" => "서명이 다른 같은 앱이 이미 설치됨 (기존 앱 삭제 후 설치)",
            "INSTALL_FAILED_VERSION_DOWNGRADE" => "설치된 버전보다 낮은 버전",
            "INSTALL_FAILED_INSUFFICIENT_STORAGE" => "저장 공간 부족",
            "INSTALL_FAILED_OLDER_SDK" => "장비의 Android 버전이 낮음",
            "INSTALL_FAILED_NO_MATCHING_ABIS" => "장비 CPU 와 맞지 않는 APK",
            "INSTALL_FAILED_TEST_ONLY" => "테스트 전용 APK",
            "INSTALL_FAILED_USER_RESTRICTED" => "장비에서 설치를 거부함 (USB 설치 허용 확인)",
            "INSTALL_FAILED_ALREADY_EXISTS" => "이미 설치되어 있음",
            "INSTALL_FAILED_INVALID_APK" or "INSTALL_PARSE_FAILED_NOT_APK" => "올바른 APK 가 아님",
            _ when code.StartsWith("INSTALL_PARSE_FAILED", StringComparison.Ordinal) => "APK 를 해석하지 못함 (손상되었거나 서명 없음)",
            _ when code.Length > 0 => code,
            _ => output.Trim().Split('\n').LastOrDefault()?.Trim() is { Length: > 0 } last ? last : "응답 없음",
        };
    }

    private void LogInstall(string line) => _installLogQueue.Enqueue(line + "\n");

    private void FlushInstallLog()
    {
        if (_installLogQueue.IsEmpty) return;
        var sb = new StringBuilder();
        int budget = 2000;
        while (budget-- > 0 && _installLogQueue.TryDequeue(out var text)) sb.Append(text);
        InstallLogAppended?.Invoke(sb.ToString());
    }
}
