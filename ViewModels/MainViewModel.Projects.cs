using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using AdbDeck.Dialogs;
using AdbDeck.Infrastructure;
using AdbDeck.Models;

namespace AdbDeck.ViewModels;

/// <summary>
/// 프로젝트: 프로젝트명 + 패키지명. 선택한 프로젝트의 패키지명이 명령의 {pkg} 에 들어가고,
/// "프로젝트 테스트" 섹션에는 그 프로젝트 전용 명령만 보인다.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>프로젝트 기능이 들어간 명령어 목록 버전.</summary>
    private const int ProjectsSinceVersion = 4;

    /// <summary>편집 창의 "위치"에서 프로젝트 전용 명령을 뜻하는 접두어.</summary>
    private const string ProjectPrefix = "프로젝트: ";

    private ProjectInfo? _selectedProject;

    public ObservableCollection<ProjectInfo> Projects { get; } = new();

    public ICommand AddProjectCommand { get; private set; } = null!;
    public ICommand EditProjectCommand { get; private set; } = null!;
    public ICommand DeleteProjectCommand { get; private set; } = null!;
    public ICommand AddProjectTestCommand { get; private set; } = null!;

    public ProjectInfo? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (!Set(ref _selectedProject, value)) return;
            Settings.SelectedProjectId = value?.Id ?? "";
            OnPropertyChanged(nameof(HasProject));
            CommandRefresh.Invalidate();   // 프로젝트 편집·삭제 버튼의 활성 상태
            RebuildGroups();
        }
    }

    public bool HasProject => _selectedProject != null;

    private void InitProjects()
    {
#if !DISTRIBUTION
        // 프로젝트 기능이 없던 데이터(또는 첫 실행)에는 기본 프로젝트를 만들어 준다.
        // 그 뒤로는 사용자가 전부 지웠더라도 다시 만들지 않는다.
        if (_data.Projects.Count == 0 && _data.CommandSetVersion < ProjectsSinceVersion)
        {
            foreach (var (id, name, package) in BuiltinCommands.DefaultProjects)
                _data.Projects.Add(new ProjectInfo { Id = id, Name = name, PackageName = package });

            // 예전의 단일 패키지명 칸에 다른 값을 넣어 썼다면 그것도 프로젝트로 옮긴다.
            var legacy = Settings.PackageName.Trim();
            if (ValidPackage.IsMatch(legacy) && _data.Projects.All(p => p.PackageName != legacy))
                _data.Projects.Add(new ProjectInfo { Name = legacy, PackageName = legacy });
            ScheduleSave();
        }
#endif

        foreach (var project in _data.Projects)
        {
            project.PropertyChanged += OnProjectChanged;
            Projects.Add(project);
        }

        _selectedProject = Projects.FirstOrDefault(p => p.Id == Settings.SelectedProjectId)
                           ?? Projects.FirstOrDefault(p => p.PackageName == Settings.PackageName.Trim())
                           ?? Projects.FirstOrDefault();
        Settings.SelectedProjectId = _selectedProject?.Id ?? "";

        AddProjectCommand = new AsyncRelayCommand(AddProjectAsync, allowConcurrent: true);
        EditProjectCommand = new AsyncRelayCommand(_ => EditProjectAsync(), _ => HasProject, allowConcurrent: true);
        DeleteProjectCommand = new AsyncRelayCommand(_ => DeleteProjectAsync(), _ => HasProject, allowConcurrent: true);
        AddProjectTestCommand = new AsyncRelayCommand(_ => EditCommandAsync(null, _selectedProject), _ => HasProject, allowConcurrent: true);
    }

    private void OnProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        ScheduleSave();
        // 섹션 제목에 프로젝트명이 들어가므로 이름이 바뀌면 다시 그린다.
        if (e.PropertyName == nameof(ProjectInfo.Name) && ReferenceEquals(sender, _selectedProject)) RebuildGroups();
    }

    private void PersistProjects()
    {
        _data.Projects = Projects.ToList();
        ScheduleSave();
    }

    /// <summary>프로젝트명·패키지명을 입력받는다. 취소하거나 값이 잘못되면 null.</summary>
    private async Task<(string Name, string Package)?> PromptProjectAsync(ProjectInfo? existing)
    {
        var values = await FormDialog.ShowAsync(
            existing == null ? "프로젝트 추가" : "프로젝트 편집",
            "명령의 {pkg} 자리에 이 프로젝트의 패키지명이 들어갑니다. 프로젝트마다 전용 테스트 명령을 따로 둘 수 있습니다.",
            new[]
            {
                new FormField { Key = "name", Label = "프로젝트명", Value = existing?.Name ?? "", Hint = "예: My App", Required = true },
                new FormField { Key = "package", Label = "패키지명", Value = existing?.PackageName ?? "", Hint = "예: com.example.app", Required = true, Mono = true },
            },
            "저장");
        if (values == null) return null;

        var name = values["name"].Trim();
        var package = values["package"].Trim();
        if (!ValidPackage.IsMatch(package))
        {
            Toast($"패키지명이 올바르지 않습니다: {package}\n예: com.example.app", ToastKind.Warning);
            return null;
        }
        if (Projects.Any(p => !ReferenceEquals(p, existing) && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Toast($"같은 이름의 프로젝트가 이미 있습니다: {name}", ToastKind.Warning);
            return null;
        }
        return (name, package);
    }

    private async Task AddProjectAsync()
    {
        if (await PromptProjectAsync(null) is not { } input) return;
        var project = new ProjectInfo { Name = input.Name, PackageName = input.Package };
        project.PropertyChanged += OnProjectChanged;
        Projects.Add(project);
        PersistProjects();
        SelectedProject = project;
    }

    private async Task EditProjectAsync()
    {
        if (_selectedProject is not { } project || await PromptProjectAsync(project) is not { } input) return;
        project.Name = input.Name;
        project.PackageName = input.Package;
    }

    private async Task DeleteProjectAsync()
    {
        if (_selectedProject is not { } project) return;
        int tests = CommandItems.Count(c => c.ProjectId == project.Id);
        var message = $"'{project.Name}' 프로젝트를 삭제할까요?"
            + (tests > 0 ? $"\n이 프로젝트 전용 테스트 명령 {tests}개도 함께 삭제됩니다." : "");
        if (await FormDialog.ShowAsync("프로젝트 삭제", message, Array.Empty<FormField>(), "삭제") == null) return;

        // 선택을 먼저 옮긴 뒤 지운다 (선택된 항목을 바로 지우면 선택이 비어 버린다).
        int index = Projects.IndexOf(project);
        SelectedProject = Projects.Count > 1 ? Projects[index == 0 ? 1 : index - 1] : null;

        project.PropertyChanged -= OnProjectChanged;
        Projects.Remove(project);
        foreach (var command in CommandItems.Where(c => c.ProjectId == project.Id).ToList())
            CommandItems.Remove(command);
        PersistProjects();
        PersistCommands();
    }
}
