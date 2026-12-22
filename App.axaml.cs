using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using AdbDeck.Services;

namespace AdbDeck;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // 두 번째로 실행한 쪽이 신호를 보내면 이 창을 앞으로 가져온다.
            if (Program.Instance is { } instance)
            {
                instance.ActivationRequested += () => Dispatcher.UIThread.Post(() =>
                {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                });
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>대화상자의 부모 창, 파일 선택 창, 클립보드에 쓰는 메인 창.</summary>
    public static Window? MainWindow
        => (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>예상하지 못한 오류를 로그에 남기고 사용자에게 알린다.</summary>
    public static void ReportError(Exception ex)
    {
        try
        {
            var folder = DataStore.ResolveFolder();
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch
        {
            // 로그를 못 남겨도 알림은 띄운다.
        }

        void Show()
        {
            if (MainWindow?.DataContext is ViewModels.MainViewModel vm)
                vm.Toast("오류가 발생했습니다\n" + ex.Message, Models.ToastKind.Error);
        }

        if (Dispatcher.UIThread.CheckAccess()) Show();
        else Dispatcher.UIThread.Post(Show);
    }
}
