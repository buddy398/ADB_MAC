using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.ViewModels;

namespace AdbDeck.Views;

public partial class CommandsView : UserControl
{
    /// <summary>콘솔에 쌓아 둘 최대 줄 수. 넘으면 오래된 줄부터 버린다.</summary>
    private const int MaxLines = 20_000;

    /// <summary>넘칠 때마다 한 줄씩 지우지 않고 이만큼 모아서 한 번에 지운다.</summary>
    private const int TrimBatch = 2_000;

    private readonly AvaloniaList<string> _lines = new();
    private MainViewModel? _vm;

    public CommandsView()
    {
        InitializeComponent();
        ConsoleList.ItemsSource = _lines;
        DataContextChanged += OnDataContextChanged;

        // 입력 칸이 ↑↓ 를 먼저 가져가지 않도록 터널 단계에서 받는다.
        AdhocBox.AddHandler(KeyDownEvent, AdhocBox_KeyDown, RoutingStrategies.Tunnel);
        ConsoleList.AddHandler(KeyDownEvent, ConsoleList_KeyDown, RoutingStrategies.Tunnel);
        TargetAddressBox.KeyDown += TargetAddressBox_KeyDown;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
        {
            _vm.ConsoleAppended -= AppendConsole;
            _vm.ConsoleCleared -= ClearConsole;
        }
        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.ConsoleAppended += AppendConsole;
            _vm.ConsoleCleared += ClearConsole;
        }
    }

    private void AppendConsole(string text)
    {
        // 끝의 줄바꿈 뒤에 생기는 빈 조각은 줄이 아니다.
        var parts = text.Replace("\r", "").Split('\n');
        int count = parts.Length > 0 && parts[^1].Length == 0 ? parts.Length - 1 : parts.Length;
        var added = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            // 맨 처음의 빈 줄(명령 사이 간격용)은 넣지 않는다.
            if (_lines.Count == 0 && added.Count == 0 && parts[i].Length == 0) continue;
            added.Add(parts[i]);
        }
        if (added.Count == 0) return;

        _lines.AddRange(added);
        if (_lines.Count > MaxLines + TrimBatch) _lines.RemoveRange(0, _lines.Count - MaxLines);

        ConsoleHint.IsVisible = false;
        ConsoleList.ScrollIntoView(_lines.Count - 1);
    }

    private void ClearConsole()
    {
        _lines.Clear();
        ConsoleHint.IsVisible = true;
    }

    /// <summary>고른 줄이 있으면 그 줄만, 없으면 전체.</summary>
    private string CollectText()
    {
        var selected = ConsoleList.SelectedItems?.Cast<string>().ToList();
        IEnumerable<string> lines = selected is { Count: > 0 }
            ? _lines.Where(new HashSet<string>(selected).Contains)   // 화면에 보이는 순서대로
            : _lines;
        return string.Join(Environment.NewLine, lines);
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || _lines.Count == 0) return;
        if (await Ui.CopyToClipboardAsync(CollectText())) _vm.Toast("출력을 클립보드에 복사했습니다.");
        else _vm.Toast("클립보드에 접근하지 못했습니다.", ToastKind.Warning);
    }

    /// <summary>출력 전체를 텍스트 파일로 저장한다 (logcat 덤프 보관용).</summary>
    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || _lines.Count == 0) return;
        try
        {
            var path = await Ui.PickSaveFileAsync("출력 저장", $"adb_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt", "txt");
            if (path == null) return;
            await File.WriteAllTextAsync(path, string.Join(Environment.NewLine, _lines));
            _vm.Toast("저장했습니다: " + path, ToastKind.Success);
        }
        catch (Exception ex)
        {
            _vm.Toast("저장하지 못했습니다\n" + ex.Message, ToastKind.Error);
        }
    }

    /// <summary>Ctrl+C (macOS 는 Cmd+C): 고른 줄을 복사한다.</summary>
    private void ConsoleList_KeyDown(object? sender, KeyEventArgs e)
    {
        bool copy = e.Key == Key.C && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta));
        if (!copy) return;
        Copy_Click(sender, e);
        e.Handled = true;
    }

    /// <summary>대상 장비 IP 칸: Enter 로 연결.</summary>
    private void TargetAddressBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm == null) return;
        if (_vm.AddTargetAddressCommand.CanExecute(null)) _vm.AddTargetAddressCommand.Execute(null);
        e.Handled = true;
    }

    private void AdhocBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        switch (e.Key)
        {
            case Key.Enter:
                if (_vm.RunAdhocCommand.CanExecute(null)) _vm.RunAdhocCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.MoveHistory(-1);
                AdhocBox.CaretIndex = AdhocBox.Text?.Length ?? 0;
                e.Handled = true;
                break;
            case Key.Down:
                _vm.MoveHistory(1);
                AdhocBox.CaretIndex = AdhocBox.Text?.Length ?? 0;
                e.Handled = true;
                break;
        }
    }
}
