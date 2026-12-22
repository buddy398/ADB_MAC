using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Windows.Input;
using Avalonia.Threading;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

public sealed partial class MainViewModel
{
    private const long MaxScanTargets = 300_000;
    private const int ScanConcurrency = 256;

    /// <summary>이 개수 이하의 IP 범위에서만 ping 으로 "포트가 닫힌 장비"를 추가로 찾는다.</summary>
    private const int MaxPingHosts = 1024;
    private const int PingTimeoutMs = 700;

    /// <summary>
    /// ADB 가 아닌 열린 포트는 이만큼만 보여 준다. 보안 장비가 모든 연결을 받아 주는 네트워크에서는
    /// 모든 IP 가 "열림"으로 나와 화면이 멈출 만큼 결과가 쌓이기 때문이다.
    /// </summary>
    private const int MaxOpenPortResults = 64;

    /// <summary>스캔 회차. 중지 뒤 늦게 도착한 결과·진행률은 회차가 달라 버린다.</summary>
    private int _scanGeneration;
    private int _openPortShown;
    private int _openPortHidden;

    private CancellationTokenSource? _scanCts;
    private bool _isScanning;
    private double _scanProgress;
    private string _scanStatus = "";

    public ObservableCollection<ScanResultItem> ScanResults { get; } = new();

    /// <summary>이 PC 의 네트워크 어댑터별 IP·게이트웨이·DNS. 네트워크가 바뀌면 자동으로 갱신된다.</summary>
    public ObservableCollection<LocalNetwork> Networks { get; } = new();

    /// <summary>스캔 화면에 보여 주는 입력 예시. 누르면 입력 칸에 채워진다.</summary>
    public IReadOnlyList<ScanExample> RangeExamples { get; } = new[]
    {
        new ScanExample("192.168.0.1-254", "마지막 자리 1~254"),
        new ScanExample("192.168.0.x", "위와 같은 뜻"),
        new ScanExample("192.168.0.50-80", "일부 구간만"),
        new ScanExample("192.168.0.57", "한 대만"),
        new ScanExample("192.168.0.x, 192.168.10.x", "여러 대역 (쉼표로 나열)"),
        new ScanExample("192.168.0.0/24", "CIDR 표기"),
        new ScanExample("192.168.x.x", "192.168 전체 · 65,534개 · 2분 안팎"),
    };

    public IReadOnlyList<ScanExample> PortExamples { get; } = new[]
    {
        new ScanExample("5555", "기본 ADB 포트"),
        new ScanExample("5555, 5556", "여러 개"),
        new ScanExample("5555-5560", "구간"),
    };

    public ICommand ScanCommand { get; private set; } = null!;
    public ICommand MdnsCommand { get; private set; } = null!;
    public ICommand UseRangeCommand { get; private set; } = null!;
    public ICommand UsePortsCommand { get; private set; } = null!;
    public ICommand RefreshNetworksCommand { get; private set; } = null!;
    public ICommand ConnectHitCommand { get; private set; } = null!;
    public ICommand AddHitCommand { get; private set; } = null!;
    public ICommand ConnectAllHitsCommand { get; private set; } = null!;

    public bool IsScanning
    {
        get => _isScanning;
        private set { if (Set(ref _isScanning, value)) OnPropertyChanged(nameof(ScanButtonText)); }
    }

    public string ScanButtonText => IsScanning ? "중지" : "스캔 시작";
    public double ScanProgress { get => _scanProgress; private set => Set(ref _scanProgress, value); }
    public string ScanStatus { get => _scanStatus; private set => Set(ref _scanStatus, value); }
    public string ScanResultTitle => $"결과 {ScanResults.Count}";

    /// <summary>연결할 수 있는 결과가 있을 때만 "모두 연결"을 보여 준다.</summary>
    public bool HasConnectableResults => ScanResults.Any(r => r.CanConnect);

    private void InitScan()
    {
        ScanCommand = new AsyncRelayCommand(ToggleScanAsync, allowConcurrent: true);
        MdnsCommand = new AsyncRelayCommand(ScanMdnsAsync);
        UseRangeCommand = new RelayCommand(p => Settings.ScanRange = p as string ?? "");
        UsePortsCommand = new RelayCommand(p => Settings.ScanPorts = p as string ?? "");
        ConnectHitCommand = new AsyncRelayCommand(p => ConnectHitAsync((ScanResultItem)p!), allowConcurrent: true);
        AddHitCommand = new RelayCommand(p => AddHit((ScanResultItem)p!));
        ConnectAllHitsCommand = new AsyncRelayCommand(ConnectAllHitsAsync);

        RefreshNetworksCommand = new RelayCommand(RefreshNetworks);
        RefreshNetworks();
        if (string.IsNullOrWhiteSpace(Settings.ScanRange) && Networks.Count > 0)
            Settings.ScanRange = Networks[0].Addresses[0].Range;

        // 랜선을 옮기거나 IP 가 바뀌면 화면의 네트워크 정보도 따라 바뀌게 한다.
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

        ScanResults.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ScanResultTitle));
            OnPropertyChanged(nameof(HasConnectableResults));
        };
    }

    private void RefreshNetworks()
    {
        Networks.Clear();
        foreach (var network in PortScanner.GetLocalNetworks()) Networks.Add(network);
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(RefreshNetworks);

    private void StopWatchingNetwork()
        => System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;

    private async Task ToggleScanAsync()
    {
        if (IsScanning)
        {
            // 취소 콜백(소켓 닫기 등)이 화면을 붙잡지 않도록 다른 스레드에서 취소한다.
            // 화면은 취소 신호를 받는 즉시 "중지됨"으로 돌아간다 (남은 시도는 뒤에서 정리된다).
            var running = _scanCts;
            ScanStatus = "중지하는 중…";
            if (running != null)
                _ = Task.Run(() =>
                {
                    try { running.Cancel(); } catch (ObjectDisposedException) { }
                });
            return;
        }

        List<IPAddress> hosts;
        List<int> ports;
        try
        {
            hosts = PortScanner.ParseHosts(Settings.ScanRange);
            ports = PortScanner.ParsePorts(Settings.ScanPorts);
        }
        catch (FormatException ex)
        {
            Toast(ex.Message, ToastKind.Warning);
            return;
        }

        long total = (long)hosts.Count * ports.Count;
        if (total > MaxScanTargets)
        {
            Toast($"스캔 대상이 너무 많습니다 ({total:N0}개). IP 범위나 포트 범위를 {MaxScanTargets:N0}개 이하로 줄이세요.", ToastKind.Warning);
            return;
        }

        // 다른 대역(무선·가상 어댑터 대역이 저장된 경우 등)을 스캔하면 장비를 찾지 못한다. 막지는 않고 알려 준다.
        RefreshNetworks();
        if (!PortScanner.AnyInLocalNetworks(hosts, Networks))
        {
            var mine = string.Join(", ", Networks.SelectMany(n => n.Addresses).Select(a => a.Range).Distinct().Take(3));
            Toast($"입력한 IP 범위가 이 {Platform.ComputerName} 의 네트워크({mine})와 다릅니다.\n" +
                  "장비가 다른 네트워크에 있으면 찾지 못할 수 있습니다. 아래 '내 네트워크' 의 범위를 누르면 바뀝니다.",
                ToastKind.Warning);
        }

        int generation = ++_scanGeneration;
        ScanResults.Clear();
        _openPortShown = 0;
        _openPortHidden = 0;
        ScanProgress = 0;
        ScanStatus = $"0 / {total:N0} 확인 중…";
        IsScanning = true;
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cts.Token.Register(() => stopped.TrySetResult());
        var work = RunScanAsync(hosts, ports, generation, cts.Token);

        try
        {
            if (await Task.WhenAny(work, stopped.Task) != work) throw new OperationCanceledException();
            ScanStatus = await work;
        }
        catch (OperationCanceledException)
        {
            ScanStatus = $"중지됨 · {ScanResults.Count}개 발견";
        }
        finally
        {
            _scanGeneration++;   // 이후에 도착하는 결과·진행률은 버린다.
            IsScanning = false;
            _scanCts = null;
            // 남은 시도가 정리된 뒤에 버린다. 그 사이의 예외는 이미 결과에 반영할 필요가 없다.
            _ = work.ContinueWith(_ =>
            {
                registration.Dispose();
                cts.Dispose();
            }, TaskScheduler.Default);
        }
    }

    /// <summary>스캔 본체. 끝나면 마지막 상태 문구를 돌려준다. 취소되면 OperationCanceledException.</summary>
    private async Task<string> RunScanAsync(List<IPAddress> hosts, List<int> ports, int generation, CancellationToken token)
    {
        long total = (long)hosts.Count * ports.Count;
        var stopwatch = Stopwatch.StartNew();
        var dispatcher = Dispatcher.UIThread;
        bool Current() => generation == _scanGeneration;
        void Post(Action action) => dispatcher.Post(() =>
        {
            if (Current()) action();
        });
        // 대기 중인 결과·진행률 콜백이 먼저 처리되도록 한 번 양보한다.
        Task Flush() => dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).GetTask();

        var progress = new Progress<int>(done =>
        {
            if (!Current()) return;
            ScanProgress = done * 100.0 / total;
            ScanStatus = $"{done:N0} / {total:N0} 확인 중 · {ScanResults.Count}개 발견";
        });

        var open = new ConcurrentDictionary<string, byte>();
        await PortScanner.ScanAsync(hosts, ports, Settings.ScanTimeoutMs, ScanConcurrency,
            hit =>
            {
                open.TryAdd(hit.Ip, 0);
                Post(() => AddScanHit(hit));
            },
            progress, token);
        await Flush();
        token.ThrowIfCancellationRequested();
        ScanProgress = 100;
        int alive = 0, late = 0;

        // 포트가 열린 곳이 없어도 "장비가 없는 것"과 "ADB 가 꺼져 있는 것"을 구분할 수 있게,
        // ping 에 응답하는 장비를 찾는다. 범위가 크면 생략한다.
        if (hosts.Count <= MaxPingHosts)
        {
            ScanStatus = $"ADB {CountAdb()}개 발견 · 응답하는 장비 확인 중…";
            var responders = new ConcurrentBag<string>();
            await PortScanner.PingAsync(hosts.Where(h => !open.ContainsKey(h.ToString())), PingTimeoutMs, 128,
                responders.Add, token);

            // ping 에 응답한 장비는 ADB 포트를 더 긴 제한 시간으로 한 번 더 두드린다.
            // 무선·절전 중인 장비는 첫 연결 응답이 제한 시간(기본 400ms)보다 늦을 수 있다.
            if (!responders.IsEmpty)
            {
                ScanStatus = $"응답한 장비 {responders.Count}대의 ADB 포트 다시 확인 중…";
                int recheckTimeout = Math.Clamp(Settings.ScanTimeoutMs * 4, 1500, 5000);
                await PortScanner.ScanAsync(responders.Select(IPAddress.Parse).ToList(), ports, recheckTimeout, 64,
                    hit =>
                    {
                        open.TryAdd(hit.Ip, 0);
                        Interlocked.Increment(ref late);
                        Post(() => AddScanHit(hit));
                    },
                    null, token);
                foreach (var ip in responders.Where(ip => !open.ContainsKey(ip)))
                {
                    alive++;
                    Post(() => AddScanResult(new ScanResultItem(ip, 0, ScanSource.Alive,
                        "Android 장비라면 USB 로 '무선 전환'을 하거나 무선 디버깅을 켜야 연결됩니다.")));
                }
            }
            await Flush();
            token.ThrowIfCancellationRequested();
        }

        return $"완료 · {total:N0}개 확인 · ADB {CountAdb()}개 발견"
               + (late > 0 ? $" (늦게 응답한 {late}개 포함)" : "")
               + (alive > 0 ? $" · 응답은 하지만 ADB 포트가 닫힌 장비 {alive}개" : "")
               + (_openPortHidden > 0 ? $" · ADB 가 아닌 열린 포트 {_openPortHidden:N0}개는 생략 (보안 장비가 연결을 가로채는 네트워크일 수 있음)" : "")
               + $" · {stopwatch.Elapsed.TotalSeconds:F1}초";
    }

    private int CountAdb() => ScanResults.Count(r => r.Source == ScanSource.Adb);

    private void AddScanHit(ScanHit hit)
    {
        if (!hit.IsAdb)
        {
            if (_openPortShown >= MaxOpenPortResults)
            {
                _openPortHidden++;
                return;
            }
            _openPortShown++;
        }
        AddScanResult(new ScanResultItem(hit.Ip, hit.Port, hit.IsAdb ? ScanSource.Adb : ScanSource.OpenPort));
    }

    private async Task ScanMdnsAsync()
    {
        if (!RequireAdb()) return;
        ScanStatus = "mDNS 서비스 검색 중…";
        var (items, raw) = await _adb.GetMdnsServicesAsync();
        foreach (var (name, service, ip, port) in items)
        {
            var source = service.Contains("pairing", StringComparison.OrdinalIgnoreCase) ? ScanSource.MdnsPairing : ScanSource.Mdns;
            AddScanResult(new ScanResultItem(ip, port, source, name));
        }
        ScanStatus = $"mDNS 검색 완료 · {items.Count}개 발견";
        if (items.Count == 0)
            Toast("mDNS 로 찾은 장비가 없습니다. 장비에서 무선 디버깅이 켜져 있는지 확인하세요.\n" + raw, ToastKind.Info);
    }

    private void AddScanResult(ScanResultItem item)
    {
        if (ScanResults.Any(r => r.Address == item.Address)) return;
        item.IsRegistered = Devices.Any(d => d.Serial == item.Address);

        // IP → 포트 순으로 정렬된 위치에 넣는다.
        uint key = PortScanner.ToUInt(item.Ip);
        int index = 0;
        while (index < ScanResults.Count)
        {
            var other = ScanResults[index];
            uint otherKey = PortScanner.ToUInt(other.Ip);
            if (otherKey > key || (otherKey == key && other.Port > item.Port)) break;
            index++;
        }
        ScanResults.Insert(index, item);
    }

    private void SyncScanRegistered()
    {
        foreach (var result in ScanResults)
            result.IsRegistered = Devices.Any(d => d.Serial == result.Address);
    }

    private void AddHit(ScanResultItem hit)
    {
        var item = GetOrAddDevice(hit.Address);
        EnsureSaved(item);
        UpdateSummary();
        SyncScanRegistered();
        Toast($"{hit.Address} 을(를) 장비 목록에 추가했습니다.", ToastKind.Success);
    }

    private async Task ConnectHitAsync(ScanResultItem hit)
    {
        if (!RequireAdb() || hit.IsBusy) return;
        hit.IsBusy = true;
        try
        {
            var item = GetOrAddDevice(hit.Address);
            EnsureSaved(item);
            await ConnectDeviceAsync(item);
            await RefreshDevicesAsync();
        }
        finally
        {
            hit.IsBusy = false;
        }
    }

    private async Task ConnectAllHitsAsync()
    {
        if (!RequireAdb()) return;
        var targets = ScanResults.Where(r => r.CanConnect && !r.IsBusy).ToList();
        if (targets.Count == 0)
        {
            Toast("연결할 스캔 결과가 없습니다.", ToastKind.Warning);
            return;
        }

        foreach (var hit in targets) hit.IsBusy = true;
        try
        {
            var results = await Task.WhenAll(targets.Select(hit =>
            {
                var item = GetOrAddDevice(hit.Address);
                EnsureSaved(item);
                return item.IsOnline ? Task.FromResult(true) : ConnectDeviceAsync(item, quiet: true);
            }));
            await RefreshDevicesAsync();
            int ok = results.Count(r => r);
            Toast($"{targets.Count}대 중 {ok}대 연결됨", ok == targets.Count ? ToastKind.Success : ToastKind.Warning);
        }
        finally
        {
            foreach (var hit in targets) hit.IsBusy = false;
        }
    }
}
