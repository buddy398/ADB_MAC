using Avalonia;
using AdbDeck.Services;

namespace AdbDeck;

internal static class Program
{
    /// <summary>앱이 떠 있는 동안 쥐고 있는 중복 실행 잠금.</summary>
    public static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            // 이미 실행 중이면 그쪽 창을 앞으로 가져오게 하고 끝낸다.
            instance.SignalFirst();
            return 0;
        }

        Instance = instance;
        instance.Listen();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
