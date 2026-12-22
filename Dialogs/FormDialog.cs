using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace AdbDeck.Dialogs;

public sealed class FormField
{
    public required string Key { get; init; }
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
    public string Hint { get; init; } = "";
    public bool IsCheck { get; init; }
    public bool Required { get; init; }
    public bool Mono { get; init; }

    /// <summary>여러 줄 입력 (Enter 로 줄바꿈).</summary>
    public bool Multiline { get; init; }

    /// <summary>null 이 아니면 직접 입력하거나 옆의 버튼으로 목록에서 고를 수 있다.</summary>
    public IReadOnlyList<string>? Options { get; init; }
}

/// <summary>입력 필드 몇 개와 확인/취소 버튼으로 이루어진 간단한 대화상자. 필드가 없으면 확인 창으로 쓴다.</summary>
public static class FormDialog
{
    public static readonly FontFamily MonoFont = new("Cascadia Mono,Consolas,Menlo,Monaco,monospace");

    /// <returns>확인하면 Key → 값 (체크 필드는 "true"/"false"), 취소하면 null.</returns>
    public static async Task<Dictionary<string, string>?> ShowAsync(
        string title, string? message, IReadOnlyList<FormField> fields, string okText = "확인", double width = 460)
    {
        var owner = App.MainWindow;
        var window = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Icon = owner?.Icon,
        };
        window[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("AppBackgroundBrush");
        window[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        if (!string.IsNullOrWhiteSpace(message))
        {
            var description = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            description[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
            root.Children.Add(description);
        }

        var readers = new List<(FormField Field, Func<string> Read, Control Control)>();
        foreach (var field in fields)
        {
            if (field.IsCheck)
            {
                var check = new CheckBox
                {
                    Content = field.Label,
                    IsChecked = field.Value == "true",
                    Margin = new Thickness(0, 10, 0, 0),
                };
                root.Children.Add(check);
                readers.Add((field, () => check.IsChecked == true ? "true" : "false", check));
                continue;
            }

            root.Children.Add(new TextBlock { Text = field.Label, FontSize = 12, Margin = new Thickness(0, 14, 0, 6) });

            var box = new TextBox { Text = field.Value, Watermark = field.Hint };
            if (field.Mono) box.FontFamily = MonoFont;
            if (field.Multiline)
            {
                box.AcceptsReturn = true;
                box.TextWrapping = TextWrapping.NoWrap;
                box.MinHeight = 84;
                box.MaxHeight = 190;
            }

            if (field.Options == null)
            {
                root.Children.Add(box);
            }
            else
            {
                // 입력 칸 + 목록 버튼. 목록에서 고르면 입력 칸에 채워지고, 없는 값은 직접 적는다.
                var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
                foreach (var option in field.Options)
                {
                    var item = new MenuItem { Header = new TextBlock { Text = option } };
                    item.Click += (_, _) => box.Text = option;
                    menu.Items.Add(item);
                }
                var pick = new Button
                {
                    Content = "▾",
                    Flyout = menu,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Stretch,
                    IsEnabled = field.Options.Count > 0,
                };
                ToolTip.SetTip(pick, "목록에서 고르기");

                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(box);
                Grid.SetColumn(pick, 1);
                row.Children.Add(pick);
                root.Children.Add(row);
            }
            readers.Add((field, () => box.Text ?? "", box));
        }

        var ok = new Button { Content = okText, IsDefault = true, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("primary");
        var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0),
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);

        bool accepted = false;
        ok.Click += (_, _) =>
        {
            foreach (var (field, read, control) in readers)
            {
                if (field.Required && string.IsNullOrWhiteSpace(read()))
                {
                    control.Focus();
                    return;
                }
            }
            accepted = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();

        // 배경을 내용 쪽에도 깔아 둔다 (창 배경만으로는 일부 환경에서 투명하게 보일 수 있다).
        var surface = new Border { Child = root };
        surface[!Border.BackgroundProperty] = new DynamicResourceExtension("AppBackgroundBrush");
        window.Content = surface;
        window.Opened += (_, _) =>
        {
            // 값이 비어 있는 첫 입력 칸(없으면 첫 칸)에서 시작한다.
            var boxes = readers.Select(r => r.Control).OfType<TextBox>().ToList();
            var first = boxes.FirstOrDefault(b => string.IsNullOrEmpty(b.Text)) ?? boxes.FirstOrDefault();
            if (first != null)
            {
                first.Focus();
                first.SelectAll();
            }
            else
            {
                ok.Focus();
            }
        };

        if (owner != null)
        {
            await window.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            await closed.Task;
        }

        return accepted ? readers.ToDictionary(r => r.Field.Key, r => r.Read()) : null;
    }
}
