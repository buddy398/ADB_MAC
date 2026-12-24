using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Material.Icons;
using AdbDeck.Dialogs;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

/// <summary>앱 전체 상태. 장비 목록과 공통 기능은 이 파일에, 스캔·명령어는 partial 파일에 있다.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const int DefaultPort = 5555;

    private readonly DataStore _store = new();
    private readonly AdbService _adb = new();
    private readonly ScrcpyService _scrcpy = new();
    private readonly AppData _data;
    private readonly DispatcherTimer _refreshTimer = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4.5) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private AppPage _page = AppPage.Devices;
    private bool _refreshing;
    private string _newAddress = "";
    private string _deviceSummary = "";
    private string _adbStatusText = "adb 확인 중…";
    private string _scrcpyStatusText = "";
    private bool _isAdbAvailable;
    private string _toastMessage = "";
    private ToastKind _toastKind;
    private bool _isToastVisible;

    public MainViewModel()
    {
        _data = _store.Load();
        Settings.PropertyChanged += OnSettingsChanged;
        _scrcpy.Exited += OnScrcpyExited;

        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); IsToastVisible = false; };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _store.Save(_data); };
        _refreshTimer.Tick += async (_, _) => await RefreshDevicesAsync();

        NavigateCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<AppPage>(p?.ToString(), out var page)) Page = page;
        });
        RefreshCommand = new AsyncRelayCommand(() => RefreshDevicesAsync(reloadDetails: true));
        ConnectNewCommand = new AsyncRelayCommand(ConnectNewAsync);
        PairCommand = new AsyncRelayCommand(PairAsync);
        SecondaryActionCommand = new AsyncRelayCommand(p => SecondaryActionAsync((DeviceItem)p!), allowConcurrent: true);
        MirrorCommand = new RelayCommand(p => ToggleMirror((DeviceItem)p!));
        MirrorSelectedCommand = new RelayCommand(MirrorSelected);
        SelectAllCommand = new RelayCommand(() => SetSelection(true));
        SelectNoneCommand = new RelayCommand(() => SetSelection(false));
        RemoveSelectedCommand = new AsyncRelayCommand(RemoveSelectedAsync);
        BrowseAdbCommand = new AsyncRelayCommand(() => BrowseToolAsync("adb", path => Settings.AdbPath = path));
        BrowseScrcpyCommand = new AsyncRelayCommand(() => BrowseToolAsync("scrcpy", path => Settings.ScrcpyPath = path));
        RestartServerCommand = new AsyncRelayCommand(RestartServerAsync);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);

        InitScan();
        InitCommands();
        InitInstall();

        // 저장된 네트워크 장비는 연결 전이라도 목록에 보여 준다.
        foreach (var saved in _data.Devices.ToList())
            if (DeviceItem.ParseAddress(saved.Serial) != null)
                GetOrAddDevice(saved.Serial);
        UpdateSummary();
    }

    public AppSettings Settings => _data.Settings;
    public ObservableCollection<DeviceItem> Devices { get; } = new();

    public IReadOnlyList<Option> MaxSizeOptions { get; } = new[]
    {
        new Option(0, "원본 해상도"),
        new Option(2560, "2560"),
        new Option(1920, "1920"),
        new Option(1600, "1600"),
        new Option(1280, "1280"),
        new Option(1024, "1024"),
        new Option(800, "800"),
    };

    /// <summary>왼쪽 메뉴: 인자로 받은 이름의 페이지로 이동한다.</summary>
    public ICommand NavigateCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ConnectNewCommand { get; }
    public ICommand PairCommand { get; }
    public ICommand SecondaryActionCommand { get; }
    public ICommand MirrorCommand { get; }
    public ICommand MirrorSelectedCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand RemoveSelectedCommand { get; }
    public ICommand BrowseAdbCommand { get; }
    public ICommand BrowseScrcpyCommand { get; }
    public ICommand RestartServerCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    public AppPage Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            // 설치 화면에 들어올 때마다 폴더를 다시 읽는다 (감시가 놓친 변경 대비).
            if (value == AppPage.Install) _ = ReloadApkFilesAsync();
        }
    }
    public string NewAddress { get => _newAddress; set => Set(ref _newAddress, value); }
    public string DeviceSummary { get => _deviceSummary; private set => Set(ref _deviceSummary, value); }
    public string AdbStatusText { get => _adbStatusText; private set => Set(ref _adbStatusText, value); }
    public string ScrcpyStatusText { get => _scrcpyStatusText; private set => Set(ref _scrcpyStatusText, value); }
    public string DataFilePath => _store.FilePath;

    public bool IsAdbAvailable
    {
        get => _isAdbAvailable;
        private set { if (Set(ref _isAdbAvailable, value)) OnPropertyChanged(nameof(AdbStatusBrush)); }
    }

    public IBrush AdbStatusBrush => IsAdbAvailable ? Palette.Ok : Palette.Error;

    public string ToastMessage { get => _toastMessage; private set => Set(ref _toastMessage, value); }
    public bool IsToastVisible { get => _isToastVisible; private set => Set(ref _isToastVisible, value); }

    public ToastKind ToastKind
    {
        get => _toastKind;
        private set
        {
            if (!Set(ref _toastKind, value)) return;
            OnPropertyChanged(nameof(ToastIcon));
            OnPropertyChanged(nameof(ToastBrush));
        }
    }

    public MaterialIconKind ToastIcon => ToastKind switch
    {
        ToastKind.Success => MaterialIconKind.CheckCircleOutline,
        ToastKind.Warning => MaterialIconKind.AlertOutline,
        ToastKind.Error => MaterialIconKind.AlertCircleOutline,
        _ => MaterialIconKind.InformationOutline,
    };

    public IBrush ToastBrush => ToastKind switch
    {
        ToastKind.Success => Palette.Ok,
        ToastKind.Warning => Palette.Warn,
        ToastKind.Error => Palette.Error,
        _ => Palette.Info,
    };

    public int SelectedCount => Devices.Count(d => d.IsSelected);
    /// <summary>명령어 화면 대상 장비 칸의 개수 표시.</summary>
    public string TargetSummary => $"선택 {SelectedCount} · 연결 {Devices.Count(d => d.IsOnline)} · 전체 {Devices.Count}";

    // ───────────────────────── 시작 / 종료 ─────────────────────────

    public async Task InitializeAsync()
    {
        await ApplyToolPathsAsync();
        ConfigureRefreshTimer();
        await RefreshDevicesAsync();

        if (Settings.AutoConnectOnStart && _adb.IsAvailable)
        {
            var targets = Devices.Where(d => d.IsAddress && d.State == DeviceState.Disconnected).ToList();
            await Task.WhenAll(targets.Select(d => ConnectDeviceAsync(d, quiet: true)));
            await RefreshDevicesAsync();
        }
    }

    public void Shutdown()
    {
        _refreshTimer.Stop();
        _saveTimer.Stop();
        _scanCts?.Cancel();
        StopWatchingNetwork();
        StopRunningCommands();
        ShutdownInstall();
        _store.Save(_data);
    }

    public void Toast(string message, ToastKind kind = ToastKind.Info)
    {
        var lines = message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        ToastMessage = lines.Length <= 3 ? string.Join("\n", lines) : string.Join("\n", lines.Take(3)) + " …";
        ToastKind = kind;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        ScheduleSave();
        switch (e.PropertyName)
        {
            case nameof(AppSettings.AdbPath):
            case nameof(AppSettings.ScrcpyPath):
                try
                {
                    await ApplyToolPathsAsync();
                    await RefreshDevicesAsync();
                }
                catch (Exception ex)
                {
                    App.ReportError(ex);
                }
                break;
            case nameof(AppSettings.ApkFolder):
                try
                {
                    await OnApkFolderChangedAsync();
                }
                catch (Exception ex)
                {
                    App.ReportError(ex);
                }
                break;
            case nameof(AppSettings.AutoRefresh):
            case nameof(AppSettings.RefreshSeconds):
                ConfigureRefreshTimer();
                break;
        }
    }

    private void ConfigureRefreshTimer()
    {
        _refreshTimer.Stop();
        _refreshTimer.Interval = TimeSpan.FromSeconds(Settings.RefreshSeconds);
        if (Settings.AutoRefresh) _refreshTimer.Start();
    }

    private async Task ApplyToolPathsAsync()
    {
        _adb.AdbPath = ToolLocator.FindAdb(Settings.AdbPath);
        _scrcpy.ScrcpyPath = ToolLocator.FindScrcpy(Settings.ScrcpyPath);

        // macOS 는 Homebrew 로 설치하는 것이 보통이라 설치 명령을 함께 알려 준다.
        ScrcpyStatusText = _scrcpy.IsAvailable
            ? _scrcpy.ScrcpyPath!
            : "scrcpy 를 찾지 못했습니다. 경로를 지정하세요." + (Platform.IsMac ? "  (설치: brew install scrcpy)" : "");

        if (_adb.IsAvailable)
        {
            var version = await _adb.GetVersionAsync();
            IsAdbAvailable = true;
            AdbStatusText = version != null ? $"{_adb.AdbPath}  (버전 {version})" : _adb.AdbPath!;
        }
        else
        {
            IsAdbAvailable = false;
            AdbStatusText = "adb 를 찾지 못했습니다. 경로를 지정하세요."
                + (Platform.IsMac ? "  (설치: brew install android-platform-tools)" : "");
        }
    }

    // ───────────────────────── 장비 목록 ─────────────────────────

    public async Task RefreshDevicesAsync(bool reloadDetails = false)
    {
        if (_refreshing || !_adb.IsAvailable) return;
        _refreshing = true;
        try
        {
            if (reloadDetails)
                foreach (var d in Devices) d.DetailsLoaded = false;

            var live = await _adb.GetDevicesAsync();
            if (live == null)
            {
                if (reloadDetails) Toast("adb devices 실행에 실패했습니다.", ToastKind.Error);
                return;
            }

            var seen = new HashSet<string>();
            foreach (var info in live)
            {
                seen.Add(info.Serial);
                var item = GetOrAddDevice(info.Serial);
                if (!string.IsNullOrEmpty(info.Model) && item.Model.Length == 0) item.Model = info.Model;
                if (!item.IsBusy) item.ApplyAdbState(info.RawState);
                if (item.IsAddress) EnsureSaved(item);
                if (item.IsOnline && !item.DetailsLoaded) _ = LoadDetailsAsync(item);
            }

            foreach (var item in Devices.ToList())
            {
                if (seen.Contains(item.Serial) || item.IsBusy) continue;
                if (item.IsAddress && FindSaved(item.Serial) != null)
                {
                    item.SetState(DeviceState.Disconnected);
                    item.DetailsLoaded = false;
                }
                else
                {
                    item.PropertyChanged -= OnDevicePropertyChanged;
                    Devices.Remove(item);
                }
            }

            UpdateSummary();
            SyncScanRegistered();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>장비별 상세 정보 조회 실패 횟수. 몇 번까지는 다음 새로고침 때 다시 시도한다.</summary>
    private readonly Dictionary<string, int> _detailFailures = new();

    private async Task LoadDetailsAsync(DeviceItem item)
    {
        item.DetailsLoaded = true;
        var details = await _adb.GetDetailsAsync(item.Serial);
        if (details == null)
        {
            // 막 연결된 직후에는 셸 명령이 한 번 실패할 수 있다. 계속 실패하는 장비를 끝없이 두드리지 않도록 3번까지만.
            int failures = _detailFailures.GetValueOrDefault(item.Serial) + 1;
            _detailFailures[item.Serial] = failures;
            if (failures < 3) item.DetailsLoaded = false;
            return;
        }
        _detailFailures.Remove(item.Serial);

        if (details.Model.Length > 0) item.Model = details.Model;
        item.Manufacturer = Capitalize(details.Manufacturer);
        item.AndroidVersion = details.AndroidVersion;
        item.Battery = details.Battery;
        item.IpAddress = details.IpAddress ?? "";

        var saved = FindSaved(item.Serial);
        if (saved != null && saved.Model != item.Model)
        {
            saved.Model = item.Model;
            ScheduleSave();
        }
    }

    private DeviceItem GetOrAddDevice(string serial)
    {
        var item = Devices.FirstOrDefault(d => d.Serial == serial);
        if (item != null) return item;

        item = new DeviceItem(serial);
        var saved = FindSaved(serial);
        if (saved != null)
        {
            item.Alias = saved.Alias ?? "";
            item.Model = saved.Model ?? "";
        }
        item.IsMirroring = _scrcpy.IsRunning(serial);
        item.PropertyChanged += OnDevicePropertyChanged;
        Devices.Add(item);
        return item;
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItem.IsSelected) or nameof(DeviceItem.State))
            UpdateSummary();
    }

    private void UpdateSummary()
    {
        int online = Devices.Count(d => d.IsOnline);
        DeviceSummary = Devices.Count == 0
            ? "등록된 장비가 없습니다"
            : $"연결됨 {online}대 · 전체 {Devices.Count}대 · 선택 {SelectedCount}대";
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(TargetSummary));
        OnPropertyChanged(nameof(InstallTargetText));
    }

    private SavedDevice? FindSaved(string serial) => _data.Devices.FirstOrDefault(d => d.Serial == serial);

    private SavedDevice EnsureSaved(DeviceItem item)
    {
        var saved = FindSaved(item.Serial);
        if (saved == null)
        {
            saved = new SavedDevice { Serial = item.Serial };
            _data.Devices.Add(saved);
        }
        var alias = item.Alias.Length > 0 ? item.Alias : null;
        var model = item.Model.Length > 0 ? item.Model : saved.Model;
        if (saved.Alias != alias || saved.Model != model)
        {
            saved.Alias = alias;
            saved.Model = model;
        }
        ScheduleSave();
        return saved;
    }

    private void SetSelection(bool selected)
    {
        foreach (var d in Devices) d.IsSelected = selected;
    }

    // ───────────────────────── 연결 ─────────────────────────

    private bool RequireAdb()
    {
        if (_adb.IsAvailable) return true;
        Toast("adb 를 찾지 못했습니다. 설정에서 경로를 지정하세요.", ToastKind.Error);
        return false;
    }

    /// <summary>"IP" 또는 "IP:포트" 를 serial 형식으로 정리한다.</summary>
    private static string? NormalizeAddress(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains(':')) text += ":" + DefaultPort;
        return DeviceItem.ParseAddress(text) is { } a ? $"{a.Host}:{a.Port}" : null;
    }

    private async Task ConnectNewAsync()
    {
        if (!RequireAdb()) return;
        var address = NormalizeAddress(NewAddress);
        if (address == null)
        {
            Toast("IP 주소 또는 IP:포트 형식으로 입력하세요. 예: 192.168.0.10:5555", ToastKind.Warning);
            return;
        }
        var item = GetOrAddDevice(address);
        EnsureSaved(item);
        NewAddress = "";
        await ConnectDeviceAsync(item);
        await RefreshDevicesAsync();
    }

    private async Task<bool> ConnectDeviceAsync(DeviceItem item, bool quiet = false)
    {
        if (item.IsBusy) return false;
        item.IsBusy = true;
        item.SetState(DeviceState.Connecting);
        try
        {
            var (ok, message) = await _adb.ConnectAsync(item.Serial);
            if (ok)
            {
                item.SetState(DeviceState.Online);
                if (!quiet) Toast($"{item.DisplayName} 연결됨", ToastKind.Success);
            }
            else
            {
                item.SetState(DeviceState.Disconnected);
                if (!quiet) Toast($"{item.Serial} 연결 실패\n{message}", ToastKind.Error);
            }
            return ok;
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    private async Task SecondaryActionAsync(DeviceItem item)
    {
        if (!RequireAdb() || item.IsBusy) return;

        if (item.Kind == DeviceKind.Usb)
        {
            await SwitchToWirelessAsync(item);
        }
        else if (item.State == DeviceState.Disconnected)
        {
            await ConnectDeviceAsync(item);
        }
        else
        {
            item.IsBusy = true;
            try
            {
                await _adb.DisconnectAsync(item.Serial);
                if (item.IsMirroring) _scrcpy.Stop(item.Serial);
            }
            finally
            {
                item.IsBusy = false;
            }
        }
        await RefreshDevicesAsync();
    }

    /// <summary>USB 로 연결된 장비를 tcpip 모드로 바꾸고 같은 장비의 IP 로 연결한다.</summary>
    private async Task SwitchToWirelessAsync(DeviceItem usb)
    {
        usb.IsBusy = true;
        try
        {
            var ip = usb.IpAddress;
            if (ip.Length == 0)
            {
                var details = await _adb.GetDetailsAsync(usb.Serial);
                ip = details?.IpAddress ?? "";
            }
            if (ip.Length == 0)
            {
                Toast("장비의 IP 주소를 찾지 못했습니다. Wi-Fi 에 연결되어 있는지 확인하세요.", ToastKind.Warning);
                return;
            }

            var (ok, message) = await _adb.EnableTcpIpAsync(usb.Serial, DefaultPort);
            if (!ok)
            {
                Toast("TCP/IP 모드 전환 실패\n" + message, ToastKind.Error);
                return;
            }

            // adbd 가 TCP 모드로 다시 뜰 때까지 잠시 기다린다.
            await Task.Delay(2000);
            var item = GetOrAddDevice($"{ip}:{DefaultPort}");
            if (item.Alias.Length == 0 && usb.Alias.Length > 0) item.Alias = usb.Alias;
            EnsureSaved(item);
            await ConnectDeviceAsync(item);
        }
        finally
        {
            usb.IsBusy = false;
        }
    }

    private async Task PairAsync()
    {
        if (!RequireAdb()) return;
        var values = await FormDialog.ShowAsync(
            "무선 디버깅 페어링",
            "장비의 개발자 옵션 → 무선 디버깅 → '페어링 코드로 기기 페어링' 화면에 표시된 주소와 코드를 입력하세요.",
            new[]
            {
                new FormField { Key = "address", Label = "페어링 주소", Hint = "192.168.0.10:37123", Required = true, Mono = true },
                new FormField { Key = "code", Label = "페어링 코드", Hint = "6자리 숫자", Required = true, Mono = true },
            },
            "페어링");
        if (values == null) return;

        var address = values["address"].Trim();
        if (DeviceItem.ParseAddress(address) == null)
        {
            Toast("페어링 주소는 IP:포트 형식이어야 합니다.", ToastKind.Warning);
            return;
        }
        var (ok, message) = await _adb.PairAsync(address, values["code"].Trim());
        Toast(ok ? "페어링 완료. 무선 디버깅 화면의 IP:포트로 연결하세요." : "페어링 실패\n" + message,
            ok ? ToastKind.Success : ToastKind.Error);
    }

    // ───────────────────────── 카드 메뉴 ─────────────────────────

    public async Task RenameDeviceAsync(DeviceItem item)
    {
        var values = await FormDialog.ShowAsync(
            "이름 변경",
            item.Serial,
            new[] { new FormField { Key = "alias", Label = "표시 이름", Value = item.Alias, Hint = item.Model.Length > 0 ? item.Model : "비워 두면 모델명 표시" } },
            "저장");
        if (values == null) return;
        item.Alias = values["alias"].Trim();
        EnsureSaved(item);
    }

    public async Task RemoveDeviceAsync(DeviceItem item)
    {
        var confirm = await FormDialog.ShowAsync(
            "목록에서 삭제",
            $"{item.DisplayName} ({item.Serial}) 을(를) 목록에서 삭제할까요? 연결되어 있으면 연결도 해제합니다.",
            Array.Empty<FormField>(),
            "삭제");
        if (confirm == null) return;

        await RemoveDeviceCoreAsync(item);
        UpdateSummary();
        SyncScanRegistered();
    }

    /// <summary>
    /// 선택한 장비를 목록에서 한꺼번에 삭제한다. USB·에뮬레이터는 연결되어 있으면 새로고침 때 다시 나타나므로
    /// 카드 메뉴와 마찬가지로 네트워크 장비(IP:포트)만 지운다.
    /// </summary>
    private async Task RemoveSelectedAsync()
    {
        var selected = Devices.Where(d => d.IsSelected).ToList();
        var targets = selected.Where(d => d.IsAddress).ToList();
        int skipped = selected.Count - targets.Count;
        if (targets.Count == 0)
        {
            Toast(selected.Count == 0
                    ? "삭제할 장비를 선택하세요."
                    : "USB·에뮬레이터 장비는 목록에서 삭제할 수 없습니다. (네트워크 장비만 가능)",
                ToastKind.Warning);
            return;
        }

        var names = string.Join("\n", targets.Take(10).Select(d => $"· {d.DisplayName} ({d.Serial})"))
                    + (targets.Count > 10 ? $"\n· 외 {targets.Count - 10}대" : "");
        var message = $"선택한 장비 {targets.Count}대를 목록에서 삭제할까요? 연결되어 있으면 연결도 해제합니다.\n\n{names}"
                      + (skipped > 0 ? $"\n\nUSB·에뮬레이터 {skipped}대는 삭제하지 않습니다." : "");
        if (await FormDialog.ShowAsync("선택 장비 삭제", message, Array.Empty<FormField>(), "삭제") == null) return;

        foreach (var item in targets)
            await RemoveDeviceCoreAsync(item);
        UpdateSummary();
        SyncScanRegistered();
        Toast($"{targets.Count}대를 목록에서 삭제했습니다.", ToastKind.Success);
    }

    /// <summary>확인 없이 장비 하나를 지운다: 미러링 중지 → 저장 목록에서 제거 → 연결 해제 → 화면 목록에서 제거.</summary>
    private async Task RemoveDeviceCoreAsync(DeviceItem item)
    {
        if (item.IsMirroring) _scrcpy.Stop(item.Serial);
        _data.Devices.RemoveAll(d => d.Serial == item.Serial);
        ScheduleSave();
        if (item.State != DeviceState.Disconnected && _adb.IsAvailable)
            await _adb.DisconnectAsync(item.Serial);
        item.PropertyChanged -= OnDevicePropertyChanged;
        Devices.Remove(item);
    }

    public void OpenShell(DeviceItem item)
    {
        if (!RequireAdb()) return;
        try
        {
            // Windows 는 cmd, macOS 는 터미널 앱에서 연다.
            Platform.OpenAdbShell(_adb.AdbPath!, item.Serial);
        }
        catch (Exception ex)
        {
            Toast("셸을 열지 못했습니다\n" + ex.Message, ToastKind.Error);
        }
    }

    public async Task CopyTextAsync(string text)
    {
        if (await Ui.CopyToClipboardAsync(text)) Toast("복사했습니다: " + text, ToastKind.Info);
        else Toast("클립보드에 접근하지 못했습니다.", ToastKind.Warning);
    }

    // ───────────────────────── scrcpy ─────────────────────────

    private void ToggleMirror(DeviceItem item)
    {
        if (item.IsMirroring)
        {
            _scrcpy.Stop(item.Serial);
            return;
        }
        StartMirror(item);
    }

    private bool StartMirror(DeviceItem item)
    {
        if (!_scrcpy.IsAvailable)
        {
            Toast("scrcpy 를 찾지 못했습니다. 설정에서 경로를 지정하세요.", ToastKind.Error);
            return false;
        }
        if (!item.IsOnline)
        {
            Toast($"{item.DisplayName} 은(는) 연결되어 있지 않습니다.", ToastKind.Warning);
            return false;
        }
        try
        {
            _scrcpy.Start(item.Serial, item.DisplayName, Settings, _adb.AdbPath);
            item.IsMirroring = true;
            return true;
        }
        catch (Exception ex)
        {
            Toast("scrcpy 실행 실패\n" + ex.Message, ToastKind.Error);
            return false;
        }
    }

    private void MirrorSelected()
    {
        var targets = Devices.Where(d => d.IsSelected && d.IsOnline && !d.IsMirroring).ToList();
        if (targets.Count == 0)
        {
            Toast("미러링할 장비를 선택하세요. (연결된 장비만 가능)", ToastKind.Warning);
            return;
        }
        foreach (var item in targets)
            if (!StartMirror(item)) break;
    }

    private void OnScrcpyExited(string serial, string? error)
    {
        var item = Devices.FirstOrDefault(d => d.Serial == serial);
        if (item != null) item.IsMirroring = false;
        if (error != null) Toast($"scrcpy 종료 ({item?.DisplayName ?? serial})\n{error}", ToastKind.Error);
    }

    // ───────────────────────── 설정 ─────────────────────────

    /// <param name="tool">확장자 없는 도구 이름 (adb, scrcpy).</param>
    private static async Task BrowseToolAsync(string tool, Action<string> apply)
    {
        var exe = Platform.Executable(tool);
        var path = await Ui.PickFileAsync(exe + " 선택", (exe, exe));
        if (path != null) apply(path);
    }

    private async Task RestartServerAsync()
    {
        if (!RequireAdb()) return;
        Toast("ADB 서버를 다시 시작하는 중…");
        await _adb.RunAsync(new[] { "kill-server" }, 10000);
        var result = await _adb.RunAsync(new[] { "start-server" }, 20000);
        await RefreshDevicesAsync(reloadDetails: true);
        Toast(result.Ok ? "ADB 서버를 다시 시작했습니다." : "ADB 서버 시작 실패\n" + result.Text,
            result.Ok ? ToastKind.Success : ToastKind.Error);
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_store.Folder);
            Platform.OpenFolder(_store.Folder);
        }
        catch (Exception ex)
        {
            Toast("폴더를 열지 못했습니다\n" + ex.Message, ToastKind.Error);
        }
    }

    private static string Capitalize(string text)
        => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
