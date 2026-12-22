using System.Text.RegularExpressions;
using Avalonia.Media;
using Material.Icons;
using AdbDeck.Infrastructure;
using AdbDeck.Models;

namespace AdbDeck.ViewModels;

public static class Palette
{
    public static readonly IBrush Ok = Make("#22A55B");
    public static readonly IBrush OkBack = Make("#2622A55B");
    public static readonly IBrush Warn = Make("#E08A00");
    public static readonly IBrush WarnBack = Make("#26E08A00");
    public static readonly IBrush Error = Make("#E5484D");
    public static readonly IBrush ErrorBack = Make("#26E5484D");
    public static readonly IBrush Info = Make("#3B82F6");
    public static readonly IBrush InfoBack = Make("#263B82F6");
    public static readonly IBrush Muted = Make("#8B8F98");
    public static readonly IBrush MutedBack = Make("#268B8F98");

    private static IBrush Make(string hex) => Brush.Parse(hex);
}

/// <summary>장비 카드 한 장에 해당하는 상태.</summary>
public sealed class DeviceItem : ObservableObject
{
    private string _alias = "";
    private string _model = "";
    private string _manufacturer = "";
    private string _androidVersion = "";
    private string _ipAddress = "";
    private string _rawState = "";
    private int? _battery;
    private DeviceState _state = DeviceState.Disconnected;
    private bool _isSelected;
    private bool _isMirroring;
    private bool _isBusy;

    public DeviceItem(string serial)
    {
        Serial = serial;
        var address = ParseAddress(serial);
        if (address != null)
        {
            Kind = DeviceKind.Network;
            Host = address.Value.Host;
            Port = address.Value.Port;
            IsAddress = true;
        }
        else if (serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
        {
            Kind = DeviceKind.Emulator;
        }
        else if (serial.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase))
        {
            Kind = DeviceKind.Network;
        }
        else
        {
            Kind = DeviceKind.Usb;
        }
    }

    public string Serial { get; }
    public DeviceKind Kind { get; }
    public string? Host { get; }
    public int Port { get; }

    /// <summary>serial 이 IP:포트 형식이라 adb connect 로 다시 붙을 수 있는 장비.</summary>
    public bool IsAddress { get; }

    /// <summary>장비 상세 정보(버전·배터리 등)를 이미 읽었는지.</summary>
    public bool DetailsLoaded { get; set; }

    public string Alias
    {
        get => _alias;
        set { if (Set(ref _alias, value ?? "")) OnPropertyChanged(nameof(DisplayName)); }
    }

    public string Model
    {
        get => _model;
        set { if (Set(ref _model, value ?? "")) OnPropertyChanged(nameof(DisplayName)); }
    }

    public string Manufacturer
    {
        get => _manufacturer;
        set { if (Set(ref _manufacturer, value ?? "")) OnPropertyChanged(nameof(DisplayName)); }
    }

    public string AndroidVersion
    {
        get => _androidVersion;
        set { if (Set(ref _androidVersion, value ?? "")) OnPropertyChanged(nameof(AndroidText)); }
    }

    public string IpAddress
    {
        get => _ipAddress;
        set { if (Set(ref _ipAddress, value ?? "")) OnPropertyChanged(nameof(IpText)); }
    }

    public int? Battery
    {
        get => _battery;
        set { if (Set(ref _battery, value)) OnPropertyChanged(nameof(BatteryText)); }
    }

    public DeviceState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsOnline));
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(StateBrush));
            OnPropertyChanged(nameof(StateBackBrush));
            OnPropertyChanged(nameof(SecondaryText));
            OnPropertyChanged(nameof(CanSecondary));
        }
    }

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public bool IsMirroring
    {
        get => _isMirroring;
        set { if (Set(ref _isMirroring, value)) OnPropertyChanged(nameof(MirrorText)); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { if (Set(ref _isBusy, value)) OnPropertyChanged(nameof(CanSecondary)); }
    }

    public bool IsOnline => State == DeviceState.Online;

    public string DisplayName
    {
        get
        {
            if (Alias.Length > 0) return Alias;
            if (Model.Length > 0)
                return Manufacturer.Length > 0 && !Model.StartsWith(Manufacturer, StringComparison.OrdinalIgnoreCase)
                    ? $"{Manufacturer} {Model}"
                    : Model;
            return Serial;
        }
    }

    public string StateText => State switch
    {
        DeviceState.Online => "연결됨",
        DeviceState.Connecting => "연결 중",
        DeviceState.Offline => "오프라인",
        DeviceState.Unauthorized => "인증 필요",
        DeviceState.Disconnected => "연결 안 됨",
        _ => _rawState,
    };

    public IBrush StateBrush => State switch
    {
        DeviceState.Online => Palette.Ok,
        DeviceState.Connecting => Palette.Info,
        DeviceState.Unauthorized => Palette.Warn,
        DeviceState.Offline => Palette.Error,
        DeviceState.Other => Palette.Warn,
        _ => Palette.Muted,
    };

    public IBrush StateBackBrush => State switch
    {
        DeviceState.Online => Palette.OkBack,
        DeviceState.Connecting => Palette.InfoBack,
        DeviceState.Unauthorized => Palette.WarnBack,
        DeviceState.Offline => Palette.ErrorBack,
        DeviceState.Other => Palette.WarnBack,
        _ => Palette.MutedBack,
    };

    public string KindText => Kind switch
    {
        DeviceKind.Network => "Wi-Fi",
        DeviceKind.Emulator => "에뮬레이터",
        _ => "USB",
    };

    /// <summary>카드 왼쪽에 보여 줄 연결 방식 아이콘.</summary>
    public MaterialIconKind KindIcon => Kind switch
    {
        DeviceKind.Network => MaterialIconKind.Wifi,
        DeviceKind.Emulator => MaterialIconKind.Monitor,
        _ => MaterialIconKind.Usb,
    };

    public string AndroidText => AndroidVersion.Length > 0 ? $"Android {AndroidVersion}" : "";
    public string BatteryText => Battery is { } level ? $"{level}%" : "";

    /// <summary>USB 장비 카드에만 보여 주는 장비의 LAN IP.</summary>
    public string IpText => Kind != DeviceKind.Network && IpAddress.Length > 0 ? IpAddress : "";

    public string MirrorText => IsMirroring ? "미러링 중지" : "미러링";

    /// <summary>두 번째 버튼: 네트워크 장비는 연결/해제, USB 장비는 무선 전환.</summary>
    public string SecondaryText => Kind switch
    {
        DeviceKind.Network => State == DeviceState.Disconnected ? "연결" : "연결 해제",
        DeviceKind.Usb => "무선 전환",
        _ => "",
    };

    public bool CanSecondary => !IsBusy && Kind switch
    {
        DeviceKind.Network => IsAddress || State != DeviceState.Disconnected,
        DeviceKind.Usb => IsOnline,
        _ => false,
    };

    public void SetState(DeviceState state, string rawState = "")
    {
        _rawState = rawState;
        State = state;
        if (state == DeviceState.Other) OnPropertyChanged(nameof(StateText));
    }

    public void ApplyAdbState(string rawState)
    {
        var state = rawState switch
        {
            "device" => DeviceState.Online,
            "offline" => DeviceState.Offline,
            "unauthorized" => DeviceState.Unauthorized,
            "connecting" or "authorizing" => DeviceState.Connecting,
            _ => DeviceState.Other,
        };
        SetState(state, rawState);
    }

    public static (string Host, int Port)? ParseAddress(string text)
    {
        var m = Regex.Match(text.Trim(), @"^(?<h>[A-Za-z0-9][A-Za-z0-9.\-]*):(?<p>\d{1,5})$");
        if (!m.Success || !int.TryParse(m.Groups["p"].Value, out var port) || port is < 1 or > 65535) return null;
        return (m.Groups["h"].Value, port);
    }
}
