using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Material.Icons;
using Material.Icons.Avalonia;
using AdbDeck.ViewModels;

namespace AdbDeck.Views;

public partial class DevicesView : UserControl
{
    public DevicesView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void AddressBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Vm == null) return;
        if (Vm.ConnectNewCommand.CanExecute(null)) Vm.ConnectNewCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>카드의 빈 곳을 누르면 명령 전송 대상으로 선택/해제한다. 버튼·체크박스를 누른 경우는 여기까지 오지 않는다.</summary>
    private void Card_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (sender is Control { DataContext: DeviceItem device })
            device.IsSelected = !device.IsSelected;
    }

    private void More_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DeviceItem device } button || Vm is not { } vm) return;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Items.Add(Item("이름 변경", MaterialIconKind.RenameOutline, () => Run(() => vm.RenameDeviceAsync(device))));
        menu.Items.Add(Item("시리얼 복사", MaterialIconKind.ContentCopy, () => Run(() => vm.CopyTextAsync(device.Serial))));
        if (device.IsOnline)
            menu.Items.Add(Item("셸 열기", MaterialIconKind.Console, () => vm.OpenShell(device)));
        if (device.IsAddress)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("목록에서 삭제", MaterialIconKind.TrashCanOutline, () => Run(() => vm.RemoveDeviceAsync(device))));
        }
        menu.ShowAt(button);
    }

    private static MenuItem Item(string header, MaterialIconKind icon, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = new MaterialIcon { Kind = icon, Width = 16, Height = 16 },
        };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>메뉴에서 시작한 비동기 작업의 오류를 놓치지 않게 한다.</summary>
    private static async void Run(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { App.ReportError(ex); }
    }
}
