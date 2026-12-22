using Avalonia.Controls;
using Avalonia.Input;
using AdbDeck.ViewModels;

namespace AdbDeck.Views;

public partial class ScanView : UserControl
{
    public ScanView()
    {
        InitializeComponent();
    }

    /// <summary>입력 칸에서 Enter 를 누르면 바로 스캔을 시작한다.</summary>
    private void Field_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainViewModel vm || vm.IsScanning) return;

        // 타임아웃 칸은 포커스를 잃어야 값이 반영되므로, 스캔 버튼으로 포커스를 옮겨 먼저 반영시킨다.
        TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        if (vm.ScanCommand.CanExecute(null)) vm.ScanCommand.Execute(null);
        e.Handled = true;
    }
}
