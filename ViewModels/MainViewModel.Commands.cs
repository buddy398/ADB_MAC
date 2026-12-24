using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Avalonia.Threading;
using AdbDeck.Dialogs;
using AdbDeck.Infrastructure;
using AdbDeck.Models;
using AdbDeck.Services;

namespace AdbDeck.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>편집 창의 섹션 선택에서 "명령 내용으로 정함"을 뜻하는 값.</summary>
    private const string AutoSection = "자동";

    /// <summary>명령 한 줄. 대기(@wait)이거나 adb 실행이다.</summary>
    private sealed record Step(string Text, bool IsWait = false, int Seconds = 0, bool IgnoreFailure = false);

    private readonly ConcurrentQueue<string> _consoleQueue = new();
    private readonly DispatcherTimer _consoleTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly List<CancellationTokenSource> _runningCommands = new();
    private readonly List<string> _history = new();
    private int _historyIndex;
    private string _commandFilter = "";
    private string _adhocText = "";
    private int _runningCount;

    /// <summary>저장된 명령어 전체 (저장 순서).</summary>
    public ObservableCollection<SavedCommand> CommandItems { get; } = new();

    /// <summary>검색어를 적용해 섹션 → 분류로 묶은 화면용 목록.</summary>
    public ObservableCollection<CommandSection> CommandSections { get; } = new();

    private IEnumerable<CommandGroup> AllGroups => CommandSections.SelectMany(s => s.Groups);

    public ICommand AddCommandCommand { get; private set; } = null!;
    public ICommand EditCommandCommand { get; private set; } = null!;
    public ICommand DeleteCommandCommand { get; private set; } = null!;
    public ICommand ToggleGroupsCommand { get; private set; } = null!;
    public ICommand RunSavedCommand { get; private set; } = null!;
    public ICommand RunAdhocCommand { get; private set; } = null!;
    public ICommand StopCommandsCommand { get; private set; } = null!;
    public ICommand ClearConsoleCommand { get; private set; } = null!;
    public ICommand AddTargetAddressCommand { get; private set; } = null!;

    private string _targetAddress = "";

    /// <summary>대상 장비 칸 아래의 IP 입력. [연결] 하면 연결해서 대상에 넣는다.</summary>
    public string TargetAddress { get => _targetAddress; set => Set(ref _targetAddress, value ?? ""); }

    /// <summary>콘솔에 덧붙일 텍스트. UI 스레드에서 발생한다.</summary>
    public event Action<string>? ConsoleAppended;
    public event Action? ConsoleCleared;

    public string CommandFilter
    {
        get => _commandFilter;
        set { if (Set(ref _commandFilter, (value ?? "").Trim())) RebuildGroups(); }
    }

    public string AdhocText { get => _adhocText; set => Set(ref _adhocText, value ?? ""); }

    public bool IsRunningCommands => _runningCount > 0;

    public string CommandCountText => $"{CommandItems.Count}개";

    private static readonly Regex ValidPackage = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$");

    private void InitCommands()
    {
        InitProjects();
#if !DISTRIBUTION
        // 배포판은 내장 명령 없이 빈 목록으로 시작한다.
        MergeBuiltinCommands();
#endif
        foreach (var command in _data.Commands) CommandItems.Add(command);
        // 실행할 때는 분류를 모두 접은 상태로 시작한다 (섹션의 접힘 상태는 그대로 둔다).
        _data.ExpandedCategories.Clear();
        RebuildGroups();

        AddCommandCommand = new AsyncRelayCommand(() => EditCommandAsync(null), allowConcurrent: true);
        EditCommandCommand = new AsyncRelayCommand(p => EditCommandAsync((SavedCommand)p!), allowConcurrent: true);
        DeleteCommandCommand = new AsyncRelayCommand(p => DeleteCommandAsync((SavedCommand)p!), allowConcurrent: true);
        ToggleGroupsCommand = new RelayCommand(ToggleGroups);
        RunSavedCommand = new AsyncRelayCommand(p => RunSavedAsync((SavedCommand)p!), allowConcurrent: true);
        RunAdhocCommand = new AsyncRelayCommand(RunAdhocAsync, allowConcurrent: true);
        StopCommandsCommand = new RelayCommand(StopRunningCommands, () => IsRunningCommands);
        AddTargetAddressCommand = new AsyncRelayCommand(AddTargetAddressAsync);
        ClearConsoleCommand = new RelayCommand(() =>
        {
            _consoleQueue.Clear();
            ConsoleCleared?.Invoke();
        });

        _consoleTimer.Tick += (_, _) => FlushConsole();
        _consoleTimer.Start();
    }

#if !DISTRIBUTION
    /// <summary>
    /// 내장 명령어 목록을 저장된 목록에 합친다. 같은 명령이 이미 있으면 분류만 채우고,
    /// 없는 것만 추가한다. 목록 버전당 한 번만 실행되므로 사용자가 지운 명령이 되살아나지 않는다.
    /// </summary>
    private void MergeBuiltinCommands()
    {
        if (_data.CommandSetVersion >= BuiltinCommands.Version) return;

        foreach (var (name, command) in BuiltinCommands.Replaced)
            _data.Commands.RemoveAll(c => c.Category.Length == 0 && c.Name == name && c.Command == command);

        foreach (var (oldCommand, newCommand) in BuiltinCommands.Updated)
            foreach (var command in _data.Commands.Where(c => c.Command == oldCommand))
                command.Command = newCommand;

        // 예전에는 명령마다 패키지명이 직접 적혀 있었다. 손대지 않은 내장 명령은 {pkg} 형태로 바꾼다.
        var builtins = BuiltinCommands.Create();
        // 프로젝트 전용 명령은 그 프로젝트의 원래 패키지명(com.dooh2.agent 등)으로 적혀 있었다.
        foreach (var builtin in builtins.Where(b => b.Command.Contains(BuiltinCommands.PackageToken)))
        {
            var packages = new List<string> { BuiltinCommands.LegacyPackage };
            var project = BuiltinCommands.DefaultProjects.FirstOrDefault(p => p.Id == builtin.ProjectId);
            if (project.Package != null && !packages.Contains(project.Package)) packages.Add(project.Package);

            foreach (var package in packages)
            {
                var legacy = builtin.Command.Replace(BuiltinCommands.PackageToken, package);
                foreach (var command in _data.Commands.Where(c => c.Command == legacy))
                {
                    command.Command = builtin.Command;
                    AdoptProject(command, builtin);
                }
            }
        }

        // 내장 명령은 문서 순서대로 앞에 두고, 사용자가 직접 만든 명령은 그 뒤에 그대로 둔다.
        var remaining = _data.Commands.ToList();
        var merged = new List<SavedCommand>();
        foreach (var builtin in builtins)
        {
            // 같은 명령이 여러 프로젝트에 있을 수 있으므로 프로젝트까지 맞는 것을 찾는다.
            var existing = remaining.FirstOrDefault(c => c.Command == builtin.Command && c.ProjectId == builtin.ProjectId)
                           ?? remaining.FirstOrDefault(c => c.Command == builtin.Command && c.ProjectId.Length == 0);
            if (existing == null)
            {
                // 이전 버전에서 이미 넣었던 명령이 없다면 사용자가 지운 것이므로 되살리지 않는다.
                if (builtin.BuiltinSince > _data.CommandSetVersion) merged.Add(builtin);
                continue;
            }
            remaining.Remove(existing);
            if (existing.Section.Length == 0) existing.Section = builtin.Section;
            AdoptProject(existing, builtin);
            if (existing.Category.Length == 0)
            {
                // 분류가 없던 예전 기본 명령은 문서의 이름·설명으로 맞춘다.
                existing.Category = builtin.Category;
                existing.Name = builtin.Name;
                existing.Description = builtin.Description;
            }
            if (builtin.Confirm) existing.Confirm = true;
            merged.Add(existing);
        }
        merged.AddRange(remaining);
        _data.Commands = merged;

        _data.CommandSetVersion = BuiltinCommands.Version;
        _data.CommandsSeeded = true;
        ScheduleSave();
    }
#endif

    /// <summary>
    /// 공통 명령이던 내장 명령을 프로젝트 전용으로 옮긴다. 이름도 내장 이름으로 맞춘다
    /// (예전 이름의 "(agent)", "Player" 같은 꼬리표는 프로젝트 안에서는 필요 없다).
    /// </summary>
    private static void AdoptProject(SavedCommand existing, SavedCommand builtin)
    {
        if (existing.ProjectId.Length > 0 || builtin.ProjectId.Length == 0) return;
        existing.ProjectId = builtin.ProjectId;
        existing.Name = builtin.Name;
    }

    // ───────────────────────── 분류 ─────────────────────────

    private static string CategoryOf(SavedCommand command)
        => string.IsNullOrWhiteSpace(command.Category) ? BuiltinCommands.Uncategorized : command.Category.Trim();

    /// <summary>내장 분류는 문서 순서대로, 그 밖의 분류는 처음 나온 순서대로, "기타"는 맨 뒤.</summary>
    private static int CategoryRank(string category)
    {
        if (category == BuiltinCommands.Uncategorized) return int.MaxValue;
        int index = Array.IndexOf(BuiltinCommands.CategoryOrder, category);
        return index >= 0 ? index : BuiltinCommands.CategoryOrder.Length;
    }

    private List<string> AllCategories()
        => CommandItems.Select(CategoryOf).Distinct().OrderBy(CategoryRank).ToList();

    /// <summary>com.bitkit.agent 같은 패키지명.</summary>
    private static readonly Regex PackageName = new(@"\b(?:com|org|net|io|kr)\.[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)+");

    /// <summary>
    /// 명령이 속한 섹션. 직접 지정한 값이 있으면 그것을 쓰고, 없으면 내용으로 정한다:
    /// PC 명령 → 내 PC, 패키지명이 들어 있으면 → 패키지, 그 밖은 → 일반.
    /// </summary>
    private static string SectionOf(SavedCommand command)
    {
        if (command.IsPc) return BuiltinCommands.SectionPc;
        if (command.ProjectId.Length > 0) return BuiltinCommands.SectionProject;
        if (!string.IsNullOrWhiteSpace(command.Section)) return command.Section.Trim();
        bool hasPackage = command.Command.Contains(BuiltinCommands.PackageToken, StringComparison.OrdinalIgnoreCase)
                          || PackageName.IsMatch(command.Command);
        return hasPackage ? BuiltinCommands.SectionPackage : BuiltinCommands.SectionGeneral;
    }

    /// <summary>정해진 순서대로. 직접 만든 섹션은 그 사이에 오고, 프로젝트 테스트는 항상 맨 아래다.</summary>
    private static int SectionRank(string section)
    {
        if (section == BuiltinCommands.SectionProject) return int.MaxValue;
        int index = Array.IndexOf(BuiltinCommands.SectionOrder, section);
        return index >= 0 ? index : BuiltinCommands.SectionOrder.Length;
    }

    /// <summary>펼쳐 둔 분류인지. 섹션이 생기기 전에 저장된 값(분류 이름만)도 인정한다.</summary>
    private bool IsExpandedSaved(string section, string category)
        => _data.ExpandedCategories.Contains(CommandGroup.MakeKey(section, category))
           || _data.ExpandedCategories.Contains(category);

    private void RebuildGroups()
    {
        bool filtering = _commandFilter.Length > 0;
        bool Matches(SavedCommand c) => !filtering
            || c.Name.Contains(_commandFilter, StringComparison.OrdinalIgnoreCase)
            || c.Command.Contains(_commandFilter, StringComparison.OrdinalIgnoreCase)
            || c.Description.Contains(_commandFilter, StringComparison.OrdinalIgnoreCase)
            || CategoryOf(c).Contains(_commandFilter, StringComparison.OrdinalIgnoreCase)
            || SectionOf(c).Contains(_commandFilter, StringComparison.OrdinalIgnoreCase);

        foreach (var old in AllGroups) old.PropertyChanged -= OnGroupChanged;
        foreach (var old in CommandSections) old.PropertyChanged -= OnSectionChanged;
        CommandSections.Clear();

        // 프로젝트 전용 명령은 그 프로젝트를 선택했을 때만 보인다.
        string selectedId = _selectedProject?.Id ?? "";
        bool Visible(SavedCommand c) => c.ProjectId.Length == 0 || c.ProjectId == selectedId;

        CommandSection MakeSection(string name, List<CommandGroup> groups)
        {
            // 저장되는 섹션 이름은 그대로 두고, 화면 제목만 프로젝트명·컴퓨터 종류에 맞춘다.
            var title = name == BuiltinCommands.SectionProject && _selectedProject != null
                ? $"{name}  |  {_selectedProject.Name}"
                : name == BuiltinCommands.SectionPc ? $"내 {Platform.ComputerName}"
                : name;
            var item = new CommandSection(name, title, groups, filtering || !_data.CollapsedSections.Contains(name));
            item.PropertyChanged += OnSectionChanged;
            return item;
        }

        // GroupBy 와 OrderBy 는 둘 다 원래 순서를 유지하므로 분류 안의 순서는 저장 순서 그대로다.
        var sections = new List<CommandSection>();
        foreach (var section in CommandItems.Where(c => Visible(c) && Matches(c)).GroupBy(SectionOf))
        {
            var groups = new List<CommandGroup>();
            foreach (var group in section.GroupBy(CategoryOf).OrderBy(g => CategoryRank(g.Key)))
            {
                // 검색 중에는 결과가 바로 보이도록 모두 펼친다.
                var item = new CommandGroup(section.Key, group.Key, group.ToList(),
                    filtering || IsExpandedSaved(section.Key, group.Key));
                item.PropertyChanged += OnGroupChanged;
                groups.Add(item);
            }
            sections.Add(MakeSection(section.Key, groups));
        }

        // 테스트 명령이 아직 없는 프로젝트도 섹션은 보여 줘서 거기서 바로 추가할 수 있게 한다.
        if (!filtering && _selectedProject != null && sections.All(s => s.Name != BuiltinCommands.SectionProject))
            sections.Add(MakeSection(BuiltinCommands.SectionProject, new List<CommandGroup>()));

        foreach (var section in sections.OrderBy(s => SectionRank(s.Name))) CommandSections.Add(section);
        OnPropertyChanged(nameof(CommandCountText));
    }

    private void OnSectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 검색 중의 펼침 상태는 임시이므로 저장하지 않는다.
        if (e.PropertyName != nameof(CommandSection.IsExpanded) || _commandFilter.Length > 0) return;
        if (sender is not CommandSection section) return;

        _data.CollapsedSections.Remove(section.Name);
        if (!section.IsExpanded) _data.CollapsedSections.Add(section.Name);
        ScheduleSave();
    }

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 검색 중의 펼침 상태는 임시이므로 저장하지 않는다.
        if (e.PropertyName != nameof(CommandGroup.IsExpanded) || _commandFilter.Length > 0) return;
        if (sender is not CommandGroup group) return;

        // 예전 형식(분류 이름만)은 같은 이름의 분류를 모두 가리키므로, 지우기 전에 섹션별 키로 풀어 둔다.
        if (_data.ExpandedCategories.Remove(group.Name))
            foreach (var other in AllGroups.Where(g => g.Name == group.Name && !ReferenceEquals(g, group)))
                if (!_data.ExpandedCategories.Contains(other.Key)) _data.ExpandedCategories.Add(other.Key);

        _data.ExpandedCategories.Remove(group.Key);
        if (group.IsExpanded) _data.ExpandedCategories.Add(group.Key);
        ScheduleSave();
    }

    /// <summary>하나라도 펼쳐져 있으면 모두 접고, 모두 접혀 있으면 모두 펼친다.</summary>
    private void ToggleGroups()
    {
        bool expand = AllGroups.All(g => !g.IsExpanded);
        foreach (var group in AllGroups.ToList()) group.IsExpanded = expand;
    }

    // ───────────────────────── 명령어 관리 ─────────────────────────

    /// <param name="forProject">새 명령을 이 프로젝트의 테스트 명령으로 추가할 때 지정한다.</param>
    private async Task EditCommandAsync(SavedCommand? existing, ProjectInfo? forProject = null)
    {
        string computer = Platform.ComputerName;
        // "위치": 자동 / 일반 / 패키지 / 프로젝트: 이름. 프로젝트를 고르면 그 프로젝트 전용 테스트 명령이 된다.
        var owner = existing != null ? Projects.FirstOrDefault(p => p.Id == existing.ProjectId) : forProject;
        string location = owner != null ? ProjectPrefix + owner.Name
            : string.IsNullOrWhiteSpace(existing?.Section) || existing!.IsPc ? AutoSection
            : existing.Section;
        var locations = new List<string> { AutoSection, BuiltinCommands.SectionGeneral, BuiltinCommands.SectionPackage };
        locations.AddRange(Projects.Select(p => ProjectPrefix + p.Name));

        var values = await FormDialog.ShowAsync(
            existing == null ? "명령어 추가" : "명령어 편집",
            "adb 뒤에 올 내용을 입력하세요. 여러 줄이면 장비마다 위에서부터 차례로 실행하고, 실패하면 거기서 멈춥니다.\n" +
            "@wait 5 — 5초 대기  ·  @try 명령 — 실패해도 계속\n" +
            $"{{pkg}} 선택한 프로젝트의 패키지명  ·  {{file}} {computer} 파일 선택  ·  {{home}} 사용자 폴더  ·  {{ip}} {{port}} {{serial}} {{id}} {{name}} 장비별 값",
            new[]
            {
                new FormField { Key = "section", Label = "위치 (섹션 또는 프로젝트)", Value = location, Options = locations },
                new FormField { Key = "category", Label = "분류", Value = existing != null ? CategoryOf(existing) : forProject != null ? "테스트" : "", Hint = "고르거나 새로 입력", Options = AllCategories() },
                new FormField { Key = "name", Label = "이름", Value = existing?.Name ?? "", Hint = "예: 스크린샷 저장", Required = true },
                new FormField { Key = "command", Label = "명령어", Value = existing?.Command ?? "", Hint = "shell input keyevent KEYCODE_HOME", Required = true, Mono = true, Multiline = true },
                new FormField { Key = "description", Label = "설명 (선택)", Value = existing?.Description ?? "" },
                new FormField { Key = "global", Label = "장비 지정 없이 한 번만 실행 (전역 명령)", Value = existing?.IsGlobal == true ? "true" : "false", IsCheck = true },
                new FormField { Key = "confirm", Label = "실행 전에 대상 장비를 보여 주고 확인 받기", Value = existing?.Confirm == true ? "true" : "false", IsCheck = true },
                new FormField { Key = "pc", Label = $"adb 가 아니라 이 {computer} 에서 {Platform.ShellName} 로 실행 (내 {computer} 섹션)", Value = existing?.IsPc == true ? "true" : "false", IsCheck = true },
                new FormField { Key = "elevated", Label = $"{computer} 명령을 관리자 권한으로 실행", Value = existing?.Elevated == true ? "true" : "false", IsCheck = true },
            },
            "저장",
            width: 620);
        if (values == null) return;

        var category = values["category"].Trim();
        var section = values["section"].Trim();
        bool isPc = values["pc"] == "true";

        // "프로젝트: 이름" 을 골랐으면 그 프로젝트 전용 명령으로 저장한다.
        ProjectInfo? project = null;
        if (!isPc && section.StartsWith(ProjectPrefix, StringComparison.Ordinal))
        {
            var projectName = section[ProjectPrefix.Length..].Trim();
            project = Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase));
            if (project == null)
            {
                Toast($"'{projectName}' 프로젝트가 없습니다. 먼저 프로젝트를 추가하세요.", ToastKind.Warning);
                return;
            }
            section = "";
        }

        var updated = new SavedCommand
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            ProjectId = project?.Id ?? "",
            // PC 명령은 항상 "내 PC" 섹션이고, "자동"은 명령 내용으로 정한다.
            Section = isPc ? BuiltinCommands.SectionPc : section == AutoSection ? "" : section,
            Category = category == BuiltinCommands.Uncategorized ? "" : category,
            Name = values["name"].Trim(),
            // PC 명령은 셸 스크립트이므로 adb 용 정리를 하지 않는다.
            Command = isPc ? values["command"].Trim() : NormalizeCommand(values["command"]),
            Description = values["description"].Trim(),
            IsGlobal = !isPc && values["global"] == "true",
            Confirm = values["confirm"] == "true",
            IsPc = isPc,
            Elevated = isPc && values["elevated"] == "true",
        };

        int index = existing == null ? -1 : CommandItems.IndexOf(existing);
        if (index >= 0) CommandItems[index] = updated;
        else CommandItems.Add(updated);

        // 방금 저장한 명령이 바로 보이도록 그 분류를 펼쳐 둔다.
        var shown = CommandGroup.MakeKey(SectionOf(updated), CategoryOf(updated));
        if (!_data.ExpandedCategories.Contains(shown)) _data.ExpandedCategories.Add(shown);
        _data.CollapsedSections.Remove(SectionOf(updated));
        PersistCommands();

        // 다른 프로젝트의 명령으로 저장했으면 그 프로젝트로 넘어가서 보여 준다.
        if (project != null && !ReferenceEquals(project, _selectedProject)) SelectedProject = project;
    }

    private async Task DeleteCommandAsync(SavedCommand command)
    {
        var confirm = await FormDialog.ShowAsync("명령어 삭제", $"'{command.Name}' 명령어를 삭제할까요?", Array.Empty<FormField>(), "삭제");
        if (confirm == null) return;
        CommandItems.Remove(command);
        PersistCommands();
    }

    private void PersistCommands()
    {
        _data.Commands = CommandItems.ToList();
        _data.CommandsSeeded = true;
        ScheduleSave();
        RebuildGroups();
    }

    // ───────────────────────── 실행 ─────────────────────────

    private Task RunSavedAsync(SavedCommand command)
        => command.IsPc
            ? RunPcCommandAsync(command)
            : RunCommandAsync(command.Command, command.IsGlobal, command.Confirm ? command.Name : null);

    /// <summary>
    /// "내 PC / 내 Mac" 명령: 장비가 아니라 이 컴퓨터에서 셸 스크립트로 한 번 실행한다.
    /// Windows 는 PowerShell, macOS 는 zsh 를 쓴다. 관리자 권한은 운영체제의 권한 요청을 거친다:
    /// Windows 는 별도 창에서 실행돼 결과가 그 창에 남고, macOS 는 암호를 물은 뒤 결과를 여기로 받는다.
    /// </summary>
    private async Task RunPcCommandAsync(SavedCommand command)
    {
        var script = command.Command.Trim();
        if (script.Length == 0) return;
        string computer = Platform.ComputerName;

        if (command.Confirm)
        {
            var intro = command.Elevated
                ? $"이 {computer} 에서 관리자 권한으로 실행합니다. "
                  + (Platform.IsWindows ? "Windows 가 권한을 물어봅니다." : "관리자 암호를 물어봅니다.")
                : $"이 {computer} 에서 {Platform.ShellName} 로 실행합니다.";
            if (await FormDialog.ShowAsync($"'{command.Name}' 실행", intro + "\n\n" + script, Array.Empty<FormField>(), "실행", width: 620) == null)
                return;
        }

        Page = AppPage.Commands;
        WriteConsole($"\n❯ {Platform.ShellName}{(command.Elevated ? " (관리자)" : "")}    — 내 {computer}\n{script}");

        if (command.Elevated && Platform.IsWindows)
        {
            try
            {
                Platform.RunElevatedWindows(script);
                WriteConsole("관리자 PowerShell 창에서 실행했습니다. 결과는 그 창에서 확인하세요.");
            }
            catch (Win32Exception)
            {
                WriteConsole("■ 권한 요청이 취소되어 실행하지 않았습니다.");
            }
            catch (Exception ex)
            {
                WriteConsole("✕ 실행 실패: " + ex.Message);
            }
            return;
        }

        var (exe, args) = Platform.ShellCommand(script, command.Elevated);
        var cts = new CancellationTokenSource();
        _runningCommands.Add(cts);
        SetRunningCount(_runningCount + 1);
        try
        {
            // 표 형태의 출력은 앞뒤로 빈 줄이 여러 개 붙으므로 연달은 빈 줄은 하나로 줄인다.
            bool lastBlank = true;
            int code = await ProcessRunner.RunStreamingAsync(
                exe,
                args,
                line =>
                {
                    bool blank = string.IsNullOrWhiteSpace(line);
                    lock (cts)
                    {
                        if (blank && lastBlank) return;
                        lastBlank = blank;
                    }
                    _consoleQueue.Enqueue(line.TrimEnd() + "\n");
                },
                cts.Token);
            if (code != 0) WriteConsole($"✕ 종료 코드 {code}");
        }
        catch (OperationCanceledException)
        {
            WriteConsole("■ 중지됨");
        }
        finally
        {
            _runningCommands.Remove(cts);
            cts.Dispose();
            SetRunningCount(_runningCount - 1);
        }
    }

    private async Task RunAdhocAsync()
    {
        var text = NormalizeCommand(AdhocText);
        if (text.Length == 0) return;

        _history.Remove(text);
        _history.Add(text);
        _historyIndex = _history.Count;
        AdhocText = "";

        // 선택한 장비가 없으면 장비 지정 없이 그대로 실행한다.
        await RunCommandAsync(text, global: SelectedCount == 0);
    }

    /// <summary>직접 입력 기록 이동. delta 가 -1 이면 이전, +1 이면 다음.</summary>
    public void MoveHistory(int delta)
    {
        if (_history.Count == 0) return;
        _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count);
        AdhocText = _historyIndex < _history.Count ? _history[_historyIndex] : "";
    }

    /// <param name="confirmName">null 이 아니면 이 이름으로 실행 확인 창을 띄운다.</param>
    private async Task RunCommandAsync(string command, bool global, string? confirmName = null)
    {
        if (!RequireAdb()) return;
        var steps = ParseSteps(command);
        if (steps.Count == 0) return;

        List<DeviceItem?> targets;
        if (global)
        {
            targets = new List<DeviceItem?> { null };
        }
        else
        {
            if (await CommandTargetDevicesAsync() is not { } devices) return;
            targets = devices.Cast<DeviceItem?>().ToList();
        }

        // {file}: 실행할 때 PC 의 파일을 한 번 고른다 (선택한 모든 장비에 같은 파일).
        string? file = null;
        if (steps.Any(s => s.Text.Contains("{file}", StringComparison.OrdinalIgnoreCase)))
        {
            bool preferApk = steps.Any(s => s.Text.Contains("install", StringComparison.OrdinalIgnoreCase) || s.Text.Contains(".apk", StringComparison.OrdinalIgnoreCase));
            file = preferApk
                ? await Ui.PickFileAsync("장비로 보낼 파일 선택", ("APK 파일", "*.apk"))
                : await Ui.PickFileAsync("장비로 보낼 파일 선택");
            if (file == null) return;
        }

        // {pkg}: 선택한 프로젝트의 패키지명으로 바꾼다.
        string? package = null;
        if (steps.Any(s => s.Text.Contains(BuiltinCommands.PackageToken, StringComparison.OrdinalIgnoreCase)))
        {
            if (_selectedProject == null)
            {
                Page = AppPage.Commands;
                Toast("{pkg} 를 쓰는 명령입니다. 명령어 화면 위에서 프로젝트를 추가하거나 선택하세요.", ToastKind.Warning);
                return;
            }
            package = _selectedProject.PackageName.Trim();
            if (!ValidPackage.IsMatch(package))
            {
                Page = AppPage.Commands;
                Toast(package.Length == 0
                    ? $"'{_selectedProject.Name}' 프로젝트의 패키지명을 입력하세요. 예: com.bitkit.agent"
                    : $"패키지명이 올바르지 않습니다: {package}\n예: com.bitkit.agent", ToastKind.Warning);
                return;
            }
        }

        if (confirmName != null && !await ConfirmRunAsync(confirmName, steps, targets, file, package)) return;
        if (!await ConfirmSharedPullPathAsync(steps, targets)) return;

        Page = AppPage.Commands;
        bool tagLines = targets.Count > 1;
        var cts = new CancellationTokenSource();
        _runningCommands.Add(cts);
        SetRunningCount(_runningCount + 1);
        try
        {
            await Task.WhenAll(targets.Select(d => RunStepsAsync(d, steps, file, package, tagLines, cts.Token)));
        }
        finally
        {
            _runningCommands.Remove(cts);
            cts.Dispose();
            SetRunningCount(_runningCount - 1);
        }
    }

    /// <summary>
    /// 명령을 보낼 장비. 선택한 장비 중 연결된 것이 있으면 그 장비들(연결 안 된 장비는 건너뜀).
    /// 선택이 없거나 선택한 장비가 모두 연결되어 있지 않으면 고르는 창을 띄운다. 취소하면 null.
    /// </summary>
    private async Task<List<DeviceItem>?> CommandTargetDevicesAsync()
    {
        var selected = Devices.Where(d => d.IsSelected).ToList();
        var targets = selected.Where(d => d.IsOnline).ToList();
        if (targets.Count > 0)
        {
            var skipped = selected.Where(d => !d.IsOnline).ToList();
            if (skipped.Count > 0)
                WriteConsole($"\n※ 연결되지 않은 장비는 건너뜁니다: {string.Join(", ", skipped.Select(d => d.DisplayName))}");
            return targets;
        }
        return await PickCommandTargetsAsync(selected.Count > 0);
    }

    /// <summary>대상 장비 칸에서 IP 로 연결하고, 연결되면 명령 대상으로 선택해 둔다.</summary>
    private async Task AddTargetAddressAsync()
    {
        if (!RequireAdb()) return;
        if (NormalizeAddress(TargetAddress) is not { } address)
        {
            Toast("IP 주소 또는 IP:포트 형식으로 입력하세요. 예: 192.168.0.10:5555", ToastKind.Warning);
            return;
        }
        var item = GetOrAddDevice(address);
        EnsureSaved(item);
        UpdateSummary();
        SyncScanRegistered();
        if (!item.IsOnline && !await ConnectDeviceAsync(item)) return;   // 실패는 ConnectDeviceAsync 가 알렸다.
        item.IsSelected = true;
        TargetAddress = "";
        await RefreshDevicesAsync();
    }

    /// <summary>
    /// 대상 장비 고르기 창: 연결된 장비를 체크하거나 IP 를 직접 넣는다. IP 는 먼저 연결한다.
    /// 고른 장비는 '대상 장비' 에 선택된 채로 남겨 다음 실행부터는 묻지 않는다.
    /// </summary>
    /// <param name="selectedOffline">선택한 장비가 있었지만 모두 연결되어 있지 않은 경우.</param>
    private async Task<List<DeviceItem>?> PickCommandTargetsAsync(bool selectedOffline)
    {
        var online = Devices.Where(d => d.IsOnline).ToList();
        string message = selectedOffline
            ? "선택한 장비가 연결되어 있지 않습니다. 명령을 보낼 장비를 고르거나 IP 를 입력하세요."
            : online.Count == 0
                ? "연결된 장비가 없습니다. IP 를 입력하면 연결한 뒤 실행합니다."
                : "명령을 보낼 장비를 고르거나 IP 를 입력하세요.";

        var fields = online.Select(d => new FormField
        {
            Key = "dev:" + d.Serial,
            Label = d.DisplayName == d.Serial ? d.Serial : $"{d.DisplayName}  ({d.Serial})",
            Value = online.Count == 1 ? "true" : "false",
            IsCheck = true,
        }).ToList();
        fields.Add(new FormField { Key = "ip", Label = "IP 로 연결해서 실행", Hint = $"IP 또는 IP:포트 (기본 {DefaultPort})", Mono = true });

        var values = await FormDialog.ShowAsync("대상 장비 선택", message, fields, "실행");
        if (values == null) return null;

        var picked = online.Where(d => values["dev:" + d.Serial] == "true").ToList();

        var ipText = values["ip"].Trim();
        if (ipText.Length > 0)
        {
            if (NormalizeAddress(ipText) is not { } address)
            {
                Toast("IP 주소 또는 IP:포트 형식으로 입력하세요. 예: 192.168.0.10:5555", ToastKind.Warning);
                return null;
            }
            var item = GetOrAddDevice(address);
            EnsureSaved(item);
            if (item.IsOnline || await ConnectDeviceAsync(item))
            {
                if (!picked.Contains(item)) picked.Add(item);
            }
            else if (picked.Count == 0)
            {
                return null;   // 연결 실패는 ConnectDeviceAsync 가 알렸다.
            }
            else
            {
                WriteConsole($"\n※ {address} 에 연결하지 못해 빼고 실행합니다.");
            }
            UpdateSummary();
            SyncScanRegistered();
        }

        if (picked.Count == 0)
        {
            Toast("명령을 보낼 장비를 체크하거나 IP 를 입력하세요.", ToastKind.Warning);
            return null;
        }

        foreach (var d in Devices) d.IsSelected = picked.Contains(d);
        return picked;
    }

    /// <summary>한 장비에서 단계들을 차례로 실행한다. 실패하면 (@try 가 아닌 한) 남은 단계를 건너뛴다.</summary>
    private async Task RunStepsAsync(DeviceItem? device, List<Step> steps, string? file, string? package, bool tagLines, CancellationToken ct)
    {
        string label = device?.DisplayName ?? "전역";
        string prefix = tagLines ? $"[{label}] " : "";

        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            try
            {
                if (step.IsWait)
                {
                    WriteConsole($"{prefix}⏱ {step.Seconds}초 대기");
                    await Task.Delay(TimeSpan.FromSeconds(step.Seconds), ct);
                    continue;
                }

                string text = Expand(step.Text, device, file, package);
                string arguments = device == null ? text : $"-s {device.Serial} {StripSerialOption(text)}";
                WriteConsole($"\n❯ adb {arguments}" + (device != null && device.DisplayName != device.Serial ? $"    — {label}" : ""));

                int code = await _adb.RunStreamingAsync(arguments, line => _consoleQueue.Enqueue(prefix + line + "\n"), ct);
                if (code == 0) continue;

                WriteConsole($"{prefix}✕ 종료 코드 {code}");
                int remaining = steps.Count - i - 1;
                if (!step.IgnoreFailure && remaining > 0)
                {
                    WriteConsole($"{prefix}■ 실패해서 남은 {remaining}단계를 건너뜁니다");
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                WriteConsole($"{prefix}■ 중지됨");
                return;
            }
        }
    }

    private static async Task<bool> ConfirmRunAsync(string name, List<Step> steps, List<DeviceItem?> targets, string? file, string? package)
    {
        var message = new StringBuilder();
        message.AppendLine(targets[0] == null
            ? "장비 지정 없이 실행합니다."
            : $"다음 {targets.Count}대 장비에 실행합니다.");
        foreach (var device in targets.Where(d => d != null).Take(12))
            message.AppendLine($"  • {device!.DisplayName}  ({device.Serial})");
        if (targets.Count > 12) message.AppendLine($"  … 외 {targets.Count - 12}대");
        message.AppendLine();
        foreach (var step in steps.Take(8))
            message.AppendLine(step.IsWait ? $"@wait {step.Seconds}" : "adb " + Expand(step.Text, null, file, package, expandEnvironment: false));
        if (steps.Count > 8) message.AppendLine($"… 외 {steps.Count - 8}줄");

        return await FormDialog.ShowAsync($"'{name}' 실행", message.ToString().TrimEnd(), Array.Empty<FormField>(), "실행", width: 620) != null;
    }

    /// <summary>여러 장비가 같은 PC 경로로 pull 하면 파일이 겹쳐 써지므로 미리 알린다.</summary>
    private static async Task<bool> ConfirmSharedPullPathAsync(List<Step> steps, List<DeviceItem?> targets)
    {
        if (targets.Count < 2) return true;
        bool shared = steps.Any(s => !s.IsWait
            && Regex.IsMatch(s.Text, @"^pull\s", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(s.Text, @"\{(id|serial|ip|name)\}", RegexOptions.IgnoreCase));
        if (!shared) return true;

        return await FormDialog.ShowAsync(
            "같은 경로로 가져오기",
            $"선택한 {targets.Count}대 장비가 모두 이 {Platform.ComputerName} 의 같은 경로로 pull 해서 파일이 서로 덮어쓰이거나 섞입니다.\n" +
            "장비별로 나누려면 명령의 저장 경로에 {id} 를 넣으세요. 예: screen_{id}.png\n\n그대로 계속할까요?",
            Array.Empty<FormField>(),
            "계속") != null;
    }

    private void StopRunningCommands()
    {
        foreach (var cts in _runningCommands.ToList())
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void SetRunningCount(int value)
    {
        _runningCount = Math.Max(0, value);
        OnPropertyChanged(nameof(IsRunningCommands));
        CommandRefresh.Invalidate();   // 중지 버튼의 활성 상태를 다시 계산한다
    }

    private void WriteConsole(string line) => _consoleQueue.Enqueue(line + "\n");

    private void FlushConsole()
    {
        if (_consoleQueue.IsEmpty) return;
        var sb = new StringBuilder();
        // 한 번에 너무 많이 그리지 않도록 틱당 분량을 제한한다 (logcat 같은 대량 출력 대비).
        int budget = 2000;
        while (budget-- > 0 && _consoleQueue.TryDequeue(out var text)) sb.Append(text);
        ConsoleAppended?.Invoke(sb.ToString());
    }

    // ───────────────────────── 명령 해석 ─────────────────────────

    /// <summary>줄마다 앞의 "adb " 를 떼고 빈 줄을 없앤다 (저장·기록용).</summary>
    private static string NormalizeCommand(string text)
        => string.Join("\n", (text ?? "").Split('\n').Select(NormalizeLine).Where(l => l.Length > 0));

    private static string NormalizeLine(string line)
    {
        line = line.Trim();
        string head = "";
        if (line.StartsWith("@try ", StringComparison.OrdinalIgnoreCase))
        {
            head = "@try ";
            line = line[5..].Trim();
        }
        foreach (var prefix in new[] { "adb.exe ", "adb " })
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                line = line[prefix.Length..].Trim();
                break;
            }
        }
        return line.Length == 0 ? "" : head + line;
    }

    private static List<Step> ParseSteps(string command)
    {
        var steps = new List<Step>();
        foreach (var raw in NormalizeCommand(command).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            if (line.StartsWith("@wait", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(line[5..].Trim(), out var seconds);
                steps.Add(new Step("", IsWait: true, Seconds: Math.Clamp(seconds, 1, 600)));
                continue;
            }

            bool ignoreFailure = false;
            if (line.StartsWith("@try ", StringComparison.OrdinalIgnoreCase))
            {
                ignoreFailure = true;
                line = line[5..].Trim();
            }
            if (line.Length > 0) steps.Add(new Step(line, IgnoreFailure: ignoreFailure));
        }
        return steps;
    }

    /// <summary>문서에서 붙여 넣은 "-s 10.10.203.x:5555 ..." 의 장비 지정은 선택한 장비로 대체한다.</summary>
    private static string StripSerialOption(string text)
        => Regex.Replace(text, @"^-s\s+\S+\s+", "");

    private static string Expand(string command, DeviceItem? device, string? file, string? package, bool expandEnvironment = true)
    {
        if (file != null) command = command.Replace("{file}", file, StringComparison.OrdinalIgnoreCase);
        // {home}: 사용자 폴더. Windows 의 C:\Users\이름, macOS 의 /Users/이름 을 같은 명령으로 쓰기 위한 것.
        if (expandEnvironment) command = command.Replace("{home}", Platform.HomeFolder, StringComparison.OrdinalIgnoreCase);
        if (package != null) command = command.Replace(BuiltinCommands.PackageToken, package, StringComparison.OrdinalIgnoreCase);
        if (device != null)
        {
            string ip = device.Host ?? device.IpAddress;
            command = command
                .Replace("{serial}", device.Serial, StringComparison.OrdinalIgnoreCase)
                .Replace("{id}", Regex.Replace(device.Serial, @"[^A-Za-z0-9._-]", "_"), StringComparison.OrdinalIgnoreCase)
                .Replace("{ip}", ip, StringComparison.OrdinalIgnoreCase)
                .Replace("{port}", device.Port > 0 ? device.Port.ToString() : "", StringComparison.OrdinalIgnoreCase)
                .Replace("{name}", device.DisplayName, StringComparison.OrdinalIgnoreCase);
        }
        // %USERPROFILE% 같은 PC 쪽 환경 변수. 정의되지 않은 이름은 그대로 둔다.
        return expandEnvironment ? Environment.ExpandEnvironmentVariables(command) : command;
    }
}
