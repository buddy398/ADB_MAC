using AdbDeck.Infrastructure;
using AdbDeck.Models;

namespace AdbDeck.ViewModels;

/// <summary>명령어 화면의 분류 한 묶음 (접고 펼 수 있다).</summary>
public sealed class CommandGroup : ObservableObject
{
    private bool _isExpanded;

    public CommandGroup(string section, string name, IReadOnlyList<SavedCommand> items, bool isExpanded)
    {
        Section = section;
        Name = name;
        Items = items;
        _isExpanded = isExpanded;
    }

    public string Section { get; }
    public string Name { get; }
    public IReadOnlyList<SavedCommand> Items { get; }
    public int Count => Items.Count;

    /// <summary>펼침 상태를 저장할 때 쓰는 키. 같은 분류 이름이 여러 섹션에 있을 수 있어 섹션을 함께 넣는다.</summary>
    public string Key => MakeKey(Section, Name);

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    public static string MakeKey(string section, string category) => $"{section}›{category}";
}

/// <summary>분류보다 한 단계 위의 묶음: 일반 / 패키지 / 내 PC.</summary>
public sealed class CommandSection : ObservableObject
{
    private bool _isExpanded;

    /// <param name="name">섹션 종류 (일반 / 패키지 / 프로젝트 테스트 / 내 PC).</param>
    /// <param name="title">화면에 보여 줄 제목. 프로젝트 테스트는 프로젝트명이 붙는다.</param>
    public CommandSection(string name, string title, IReadOnlyList<CommandGroup> groups, bool isExpanded)
    {
        Name = name;
        Title = title;
        Groups = groups;
        _isExpanded = isExpanded;
    }

    public string Name { get; }
    public string Title { get; }
    public IReadOnlyList<CommandGroup> Groups { get; }
    public int Count => Groups.Sum(g => g.Count);

    /// <summary>프로젝트 테스트 섹션에만 "테스트 명령 추가" 버튼을 보여 준다.</summary>
    public bool IsProject => Name == BuiltinCommands.SectionProject;

    public bool IsEmpty => Groups.Count == 0;

    /// <summary>섹션 제목을 눌러 안의 분류 전체를 접고 편다.</summary>
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    public string Description => Name switch
    {
        BuiltinCommands.SectionGeneral => "어느 장비에나 쓰는 명령",
        BuiltinCommands.SectionPackage => "{pkg} 자리에 선택한 프로젝트의 패키지명이 들어가는 공통 명령",
        BuiltinCommands.SectionProject => "선택한 프로젝트 전용 테스트 명령",
        BuiltinCommands.SectionPc => $"장비가 아니라 이 {Services.Platform.ComputerName} 에서 {Services.Platform.ShellName} 로 실행",
        _ => "",
    };
}
