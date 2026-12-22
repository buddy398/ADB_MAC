using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.ViewModels;

namespace AdbDeck.Views;

public partial class InstallView : UserControl
{
    /// <summary>기록에 쌓아 둘 최대 줄 수. 넘으면 오래된 줄부터 버린다.</summary>
    private const int MaxLines = 10_000;
    private const int TrimBatch = 1_000;

    private readonly AvaloniaList<string> _lines = new();
    private MainViewModel? _vm;

    public InstallView()
    {
        InitializeComponent();
        LogList.ItemsSource = _lines;
        DataContextChanged += OnDataContextChanged;
        LogList.AddHandler(KeyDownEvent, LogList_KeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
        {
            _vm.InstallLogAppended -= AppendLog;
            _vm.InstallLogCleared -= ClearLog;
        }
        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.InstallLogAppended += AppendLog;
            _vm.InstallLogCleared += ClearLog;
        }
    }

    private void AppendLog(string text)
    {
        var parts = text.Replace("\r", "").Split('\n');
        int count = parts.Length > 0 && parts[^1].Length == 0 ? parts.Length - 1 : parts.Length;
        var added = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            // 맨 처음의 빈 줄(설치 사이 간격용)은 넣지 않는다.
            if (_lines.Count == 0 && added.Count == 0 && parts[i].Length == 0) continue;
            added.Add(parts[i]);
        }
        if (added.Count == 0) return;

        _lines.AddRange(added);
        if (_lines.Count > MaxLines + TrimBatch) _lines.RemoveRange(0, _lines.Count - MaxLines);

        LogHint.IsVisible = false;
        LogList.ScrollIntoView(_lines.Count - 1);
    }

    private void ClearLog()
    {
        _lines.Clear();
        LogHint.IsVisible = true;
    }

    /// <summary>고른 줄이 있으면 그 줄만, 없으면 전체.</summary>
    private string CollectText()
    {
        var selected = LogList.SelectedItems?.Cast<string>().ToList();
        IEnumerable<string> lines = selected is { Count: > 0 }
            ? _lines.Where(new HashSet<string>(selected).Contains)
            : _lines;
        return string.Join(Environment.NewLine, lines);
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || _lines.Count == 0) return;
        if (await Ui.CopyToClipboardAsync(CollectText())) _vm.Toast("설치 기록을 클립보드에 복사했습니다.");
        else _vm.Toast("클립보드에 접근하지 못했습니다.", ToastKind.Warning);
    }

    /// <summary>Ctrl+C (macOS 는 Cmd+C): 고른 줄을 복사한다.</summary>
    private void LogList_KeyDown(object? sender, KeyEventArgs e)
    {
        bool copy = e.Key == Key.C && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta));
        if (!copy) return;
        Copy_Click(sender, e);
        e.Handled = true;
    }

    /// <summary>폴더 경로를 직접 입력하고 Enter 를 누르면 바로 반영한다.</summary>
    private void FolderBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm == null) return;
        _vm.Settings.ApkFolder = FolderBox.Text?.Trim() ?? "";
        e.Handled = true;
    }
}
