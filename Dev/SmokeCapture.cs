#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using AdbDeck.Models;
using AdbDeck.ViewModels;

namespace AdbDeck.Dev;

/// <summary>
/// 개발용 스모크 테스트 (Debug 빌드 전용). 화면을 PNG 로 저장하고 종료한다.
///   AdbDeck --shot 폴더 [--light|--dark] [--runsaved "명령 이름"]... [--run "adb 인자"]... [--scan IP범위]
/// --runsaved 에 "project=이름" 을 주면 그 프로젝트를 선택한다.
/// </summary>
internal static class SmokeCapture
{
    public static async Task RunIfRequestedAsync(Window window, Control root, MainViewModel vm)
    {
        var args = Environment.GetCommandLineArgs();
        var folder = Value(args, "--shot");
        if (folder == null) return;
        Directory.CreateDirectory(folder);

        if (args.Contains("--light")) Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        if (args.Contains("--dark")) Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        await Task.Delay(2500);

        foreach (var page in Enum.GetValues<AppPage>())
        {
            vm.Page = page;
            await Task.Delay(400);
            Save(root, Path.Combine(folder, page + ".png"));
        }

        // 명령어 화면: 대상 장비를 두 대 고른 모습.
        vm.Page = AppPage.Commands;
        foreach (var d in vm.Devices.Take(2)) d.IsSelected = true;
        await Task.Delay(400);
        Save(root, Path.Combine(folder, "CommandsSelected.png"));
        foreach (var d in vm.Devices) d.IsSelected = false;

        // 명령어 화면: 분류를 모두 접어 섹션 전체가 보이게 한 모습.
        vm.ToggleGroupsCommand.Execute(null);
        await Task.Delay(400);
        Save(root, Path.Combine(folder, "CommandsCollapsed.png"));
        vm.ToggleGroupsCommand.Execute(null);
        await Task.Delay(200);

        // 스캔 화면: 입력 예시를 펼친 모습.
        vm.Page = AppPage.Scan;
        bool examples = vm.Settings.ScanExamplesExpanded;
        vm.Settings.ScanExamplesExpanded = true;
        await Task.Delay(400);
        Save(root, Path.Combine(folder, "ScanExamples.png"));
        vm.Settings.ScanExamplesExpanded = examples;

        // 대화상자: 명령어 추가 창을 띄우고 캡처한 뒤 닫는다.
        vm.Page = AppPage.Commands;
        vm.AddCommandCommand.Execute(null);
        await Task.Delay(1200);
        var lifetime = Application.Current!.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var dialog = lifetime?.Windows.FirstOrDefault(w => !ReferenceEquals(w, window) && w.IsVisible);
        if (dialog?.Content is Control content)
        {
            Save(content, Path.Combine(folder, "Dialog.png"));
            dialog.Close();
            await Task.Delay(300);
        }

        // 출력이 도착한 시각을 함께 남겨서 어디서 시간이 걸리는지 볼 수 있게 한다.
        string log = "";
        vm.ConsoleAppended += text => log += $"[{DateTime.Now:HH:mm:ss.fff}] {text}";
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsRunningCommands))
                log += $"[{DateTime.Now:HH:mm:ss.fff}] (실행 중 = {vm.IsRunningCommands})\n";
        };

        // 저장된 명령을 이름으로 실행.
        var saved = Values(args, "--runsaved");
        if (saved.Count > 0)
        {
            vm.SelectAllCommand.Execute(null);
            foreach (var name in saved)
            {
                if (name.StartsWith("project="))
                {
                    vm.SelectedProject = vm.Projects.FirstOrDefault(p => p.Name == name[8..]);
                    await Task.Delay(300);
                    log += $"\n[프로젝트 → {vm.SelectedProject?.Name ?? "(없음)"} / {vm.SelectedProject?.PackageName}]\n";

                    // 프로젝트 테스트 섹션만 펼쳐서 찍는다.
                    var expanded = vm.CommandSections.ToDictionary(s => s, s => s.IsExpanded);
                    foreach (var s in vm.CommandSections) s.IsExpanded = s.IsProject;
                    await Task.Delay(400);
                    Save(root, Path.Combine(folder, $"Project-{vm.Projects.IndexOf(vm.SelectedProject!)}.png"));
                    foreach (var (s, was) in expanded) s.IsExpanded = was;
                    continue;
                }

                var command = vm.CommandItems.FirstOrDefault(c => c.Name == name);
                if (command == null) { log += $"[없는 명령: {name}]\n"; continue; }
                vm.RunSavedCommand.Execute(command);
                await WaitForCommandsAsync(vm);
            }
        }

        // 직접 입력 명령 실행. "\n" 은 줄바꿈으로 바꾼다.
        var runs = Values(args, "--run");
        if (Value(args, "--runfile") is { } runFile && File.Exists(runFile))
            runs.AddRange(File.ReadAllLines(runFile).Where(l => l.Trim().Length > 0));
        if (runs.Count > 0)
        {
            vm.SelectAllCommand.Execute(null);
            foreach (var command in runs)
            {
                vm.AdhocText = command.Replace("\\n", "\n");
                vm.RunAdhocCommand.Execute(null);
                await WaitForCommandsAsync(vm);
            }
        }

        if (saved.Count > 0 || runs.Count > 0)
        {
            vm.Page = AppPage.Commands;
            await Task.Delay(400);
            Save(root, Path.Combine(folder, "Run.png"));
            log += $"\n[토스트: {vm.ToastMessage.Replace('\n', ' ')}]\n";
            File.WriteAllText(Path.Combine(folder, "run.txt"), log);
        }

        // 포트 스캔.
        if (Value(args, "--scan") is { } range)
        {
            var previous = vm.Settings.ScanRange;
            vm.Settings.ScanRange = range;
            vm.Page = AppPage.Scan;
            vm.ScanCommand.Execute(null);
            await Task.Delay(1000);
            while (vm.IsScanning) await Task.Delay(200);
            await Task.Delay(400);
            Save(root, Path.Combine(folder, "ScanResult.png"));
            File.WriteAllText(Path.Combine(folder, "scan.txt"),
                vm.ScanStatus + "\n" + string.Join("\n", vm.ScanResults.Select(r => $"{r.Address}  {r.SourceText}")));
            vm.Settings.ScanRange = previous;
        }

        await Task.Delay(400);
        window.Close();
    }

    private static async Task WaitForCommandsAsync(MainViewModel vm)
    {
        await Task.Delay(1500);
        while (vm.IsRunningCommands) await Task.Delay(200);
        await Task.Delay(300);
    }

    private static string? Value(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static List<string> Values(string[] args, string name)
    {
        var values = new List<string>();
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == name) values.Add(args[i + 1]);
        return values;
    }

    private static void Save(Control control, string path)
    {
        double scale = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1;
        var size = control.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;

        using var bitmap = new RenderTargetBitmap(
            new PixelSize((int)(size.Width * scale), (int)(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        bitmap.Render(control);
        bitmap.Save(path);
    }
}
#endif
