using Avalonia.Controls;
using Avalonia.Interactivity;
using AdbDeck.ViewModels;

namespace AdbDeck;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
#if DISTRIBUTION
        // 배포판: 명령어 메뉴와 화면을 아예 떼어 낸다.
        ((Panel)CommandsNav.Parent!).Children.Remove(CommandsNav);
        ((Panel)CommandsPage.Parent!).Children.Remove(CommandsPage);
#endif
        DataContext = _vm;
        Loaded += OnLoaded;
        Closed += (_, _) => _vm.Shutdown();
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _vm.InitializeAsync();
#if DEBUG
            await Dev.SmokeCapture.RunIfRequestedAsync(this, Root, _vm);
#endif
        }
        catch (Exception ex)
        {
            App.ReportError(ex);
        }
    }
}
